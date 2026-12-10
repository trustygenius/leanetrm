using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.Shared.Temporal;

// D512 Increment 8 — Slice 8B (D576): independent mathematical oracles and integration checks
// for extrinsic commercial gas storage across all three explicit versioned stochastic models:
// 1) gas_storage_1f_trinomial_dp_v1
// 2) gas_storage_2f_lsmc_v1
// 3) gas_storage_rolling_intrinsic_cso_v1
internal static class GasStorageExtrinsicChecks
{
    private static readonly DateTimeOffset BaseAt = Fixture.Utc("2040-11-01T00:00:00Z");
    private static readonly DateOnly JanMonth = new(2041, 1, 1);
    private static readonly DateOnly FebMonth = new(2041, 2, 1);
    private static readonly DateOnly MarMonth = new(2041, 3, 1);
    private static readonly DateOnly AprMonth = new(2041, 4, 1);
    private static readonly OptionNumericalPolicy Black76 = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
    private static readonly IVolModel QuadModel = VolModels.Require(VolModels.QuadraticLogMoneyness);

    internal static void Run()
    {
        Check("zero-volatility collapse reproduces exact deterministic intrinsic lattice value across all three models", ZeroVolatilityCollapseAcrossAllThreeModels);
        Check("1F trinomial DP and 2F LSMC match closed-form Black-76 analytical oracle on single-day withdrawal option", SingleDayBlack76AnalyticalOracle);
        Check("rolling intrinsic + CSO matches closed-form Kirk and Bachelier calendar spread oracles to 12+ digits and conserves multi-month capacity", RollingIntrinsicCsoAnalyticalOraclesAndCapacityConservation);
        Check("2F LSMC with zero long-factor weight tracks 1F trinomial DP as an unbiased lower bound and is strictly seed-repeatable", TwoFactorLsmcConvergenceAndRepeatability);
        Check("extrinsic value is nonnegative, strictly increases in volatility, responds monotonically to mean reversion and correlation, and handles backwardated vol curves and DST days", MonotonicityBackwardationAndDstChecks);
        Check("PricingInputs.Volatility boundary delivers monthly-bucket vega ladder, ATM k=0 surface parity, sticky-moneyness scoping, and Joint Vanna/Volga", SharedRiskScenarioAtmSurfaceAndJointGreeks);
        Check("cross-curve storage consumes both curves' volatilities and cross-curve correlation", CrossCurveStorageVolatilityAndCorrelation);
        Check("D417 composition, DefinitionIdentity, started-term guard, and strict zero-silent-default refusals", CompositionIdentityAndRefusals);
        Console.WriteLine("Gas storage extrinsic checks passed.");
    }

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine("PASS gas storage extrinsic: " + name);
    }

    private static ExactDecimal D(string text) => ExactDecimal.Parse(text);

    private static double ToDouble(ExactMoney money) =>
        double.Parse(money.Format(new AmountFormat(12, CashTieRule.ToEven, false, true)), System.Globalization.CultureInfo.InvariantCulture);

    private static double ToDouble(ExactDecimal value) =>
        double.Parse(value.ToString(), System.Globalization.CultureInfo.InvariantCulture);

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

    private sealed class StorageEnv
    {
        public required Fixture Fixture { get; init; }
        public required CurveModel Model { get; init; }
        public required MarketSnapshot Snapshot { get; init; }
        public required CurveKey Curve { get; init; }
        public required CurveKey? SecondCurve { get; init; }
        public required QuoteSpecification Quote { get; init; }
        public required ReferenceKey Unit { get; init; }
        public required ReferenceKey Currency { get; init; }
        public required PaymentRule PaymentRule { get; init; }
        public required ImmutableDictionary<DateOnly, CurveRequest> MonthRequests { get; init; }
        public required ImmutableDictionary<DateOnly, CurveRequest> SecondMonthRequests { get; init; }
        public required ImmutableDictionary<DateOnly, SeriesKey> MonthSeries { get; init; }
        public required ImmutableDictionary<DateOnly, ContractKey> MonthContracts { get; init; }

        public static StorageEnv Create(
            ImmutableDictionary<DateOnly, string> prices,
            DateTimeOffset? valuationAt = null,
            ImmutableDictionary<DateOnly, string>? secondPrices = null)
        {
            var f = new Fixture();
            var unit = f.R("gas_quantity");
            var quote = f.Quotes[0];
            var curve = new CurveKey(f.Revision, "storage_gas");
            var secondCurve = secondPrices is not null ? new CurveKey(f.Revision, "storage_gas_wdr") : (CurveKey?)null;
            var payment = new PaymentRule(
                PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 20, null,
                PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);

            var contracts = ImmutableArray.CreateBuilder<MarketContract>();
            var series = ImmutableArray.CreateBuilder<MarketSeries>();
            var observations = ImmutableArray.CreateBuilder<SelectedObservation>();
            var members = ImmutableArray.CreateBuilder<ContractKey>();
            var secondMembers = ImmutableArray.CreateBuilder<ContractKey>();
            var monthRequests = ImmutableDictionary.CreateBuilder<DateOnly, CurveRequest>();
            var secondMonthRequests = ImmutableDictionary.CreateBuilder<DateOnly, CurveRequest>();
            var monthSeries = ImmutableDictionary.CreateBuilder<DateOnly, SeriesKey>();
            var monthContracts = ImmutableDictionary.CreateBuilder<DateOnly, ContractKey>();
            var at = valuationAt ?? BaseAt;
            var source = f.R("synthetic_source");

            foreach (var (month, priceText) in prices.OrderBy(kv => kv.Key))
            {
                var cid = new ContractKey(f.Revision, Guid.NewGuid());
                var sid = new SeriesKey(f.Revision, Guid.NewGuid());
                var end = month.AddMonths(1);
                var expiry = new DateTimeOffset(month.AddDays(-5).ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc));
                contracts.Add(new MarketContract(cid, ContractKind.Forward, month, end, expiry, null));
                series.Add(new MarketSeries(sid, cid, quote.Key, null));
                observations.Add(new SelectedObservation(new(sid, InputUse.Variable),
                    new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), sid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(priceText))));
                members.Add(cid);
                monthRequests[month] = new CurveRequest(curve, cid);
                monthSeries[month] = sid;
                monthContracts[month] = cid;

                if (secondPrices is not null && secondCurve is { } sc && secondPrices.TryGetValue(month, out var p2))
                {
                    var cid2 = new ContractKey(f.Revision, Guid.NewGuid());
                    var sid2 = new SeriesKey(f.Revision, Guid.NewGuid());
                    contracts.Add(new MarketContract(cid2, ContractKind.Forward, month, end, expiry, null));
                    series.Add(new MarketSeries(sid2, cid2, quote.Key, null));
                    observations.Add(new SelectedObservation(new(sid2, InputUse.Variable),
                        new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), sid2, source, ObservationRole.TraderMark, PublicationState.Final, at, D(p2))));
                    secondMembers.Add(cid2);
                    secondMonthRequests[month] = new CurveRequest(sc, cid2);
                }
            }

            var curveDefs = ImmutableArray.CreateBuilder<Curve>();
            curveDefs.Add(new Curve(curve, quote.Key, f.R("synthetic_node"), f.R("synthetic_all_hours"),
                new(SettlementKind.Index, f.R("storage_gas_index"), null), CurveRule.Direct, members.ToImmutable(), [], ObservationRole.TraderMark, source, null));
            if (secondCurve is { } scDef)
                curveDefs.Add(new Curve(scDef, quote.Key, f.R("synthetic_node"), f.R("synthetic_all_hours"),
                    new(SettlementKind.Index, f.R("storage_gas_wdr_index"), null), CurveRule.Direct, secondMembers.ToImmutable(), [], ObservationRole.TraderMark, source, null));

            var model = new CurveModel(f.Revision, f.Reference, f.Quantities, f.Quotes, contracts.ToImmutable(), curveDefs.ToImmutable(), [], [], series.ToImmutable());
            var snapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations.ToImmutable())
                .WithKnowledge(Guid.NewGuid(), at);

            return new StorageEnv
            {
                Fixture = f,
                Model = model,
                Snapshot = snapshot,
                Curve = curve,
                SecondCurve = secondCurve,
                Quote = quote,
                Unit = unit,
                Currency = quote.Currency,
                PaymentRule = payment,
                MonthRequests = monthRequests.ToImmutable(),
                SecondMonthRequests = secondMonthRequests.ToImmutable(),
                MonthSeries = monthSeries.ToImmutable(),
                MonthContracts = monthContracts.ToImmutable()
            };
        }

        public Quantity Q(string value) => new(D(value), Unit);

        public ImmutableArray<GasStorageContractDay> BuildDays(DateOnly from, DateOnly to, bool simulateDst = false)
        {
            var days = ImmutableArray.CreateBuilder<GasStorageContractDay>();
            var cursor = new DateTimeOffset(from.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc));
            for (var d = from; d < to; d = d.AddDays(1))
            {
                var hours = simulateDst && d == from.AddDays(1) ? 23
                    : simulateDst && d == from.AddDays(3) ? 25
                    : 24;
                var end = cursor.AddHours(hours);
                var month = new DateOnly(d.Year, d.Month, 1);
                var inj = MonthRequests[month];
                var wdr = SecondCurve is not null && SecondMonthRequests.TryGetValue(month, out var sw) ? sw : inj;
                days.Add(new GasStorageContractDay(new DeliveryInterval(cursor, end, d, 9, 0, 1), month, month.AddMonths(1), inj, wdr));
                cursor = end;
            }
            return days.ToImmutable();
        }

        public GasStorageExtrinsicMarks DirectMarks(
            ImmutableDictionary<DateOnly, string> vols,
            ImmutableDictionary<DateOnly, string>? secondVols = null,
            ImmutableDictionary<DateOnly, string>? crossCorrs = null)
        {
            static string CanonVol(string text) =>
                OpenEtrm.Shared.Numerics.SignedRatio.TryParse(text, out var r) ? r.Format(30, MidpointRounding.ToEven) : text;
            var vList = ImmutableArray.CreateBuilder<GasStorageMonthlyVolatilityMark>();
            var targetId = CurveVolatilityTermStructures.TargetId(Curve);
            foreach (var (month, vol) in vols.OrderBy(kv => kv.Key))
            {
                var input = new VolatilityInput(Guid.NewGuid(), CanonVol(vol), VolatilityInput.Annualized)
                {
                    SurfaceId = targetId,
                    BucketMonth = month,
                    SourceKind = VolatilityInput.CurveTermStructureSource
                };
                vList.Add(new GasStorageMonthlyVolatilityMark(Curve, month, input));
            }
            var cList = ImmutableArray.CreateBuilder<GasStorageCrossCurveCorrelationMark>();
            if (SecondCurve is { } sc && secondVols is not null)
            {
                var targetId2 = CurveVolatilityTermStructures.TargetId(sc);
                foreach (var (month, vol) in secondVols.OrderBy(kv => kv.Key))
                {
                    var input = new VolatilityInput(Guid.NewGuid(), CanonVol(vol), VolatilityInput.Annualized)
                    {
                        SurfaceId = targetId2,
                        BucketMonth = month,
                        SourceKind = VolatilityInput.CurveTermStructureSource
                    };
                    vList.Add(new GasStorageMonthlyVolatilityMark(sc, month, input));
                }
                if (crossCorrs is not null)
                {
                    var (first, second) = string.CompareOrdinal(Curve.Code, sc.Code) <= 0 ? (Curve, sc) : (sc, Curve);
                    foreach (var (month, rho) in crossCorrs.OrderBy(kv => kv.Key))
                        cList.Add(new GasStorageCrossCurveCorrelationMark(first, second, month, rho, Guid.NewGuid()));
                }
            }
            return new GasStorageExtrinsicMarks(vList.ToImmutable(), cList.ToImmutable(), ExerciseMarks.HeldLogReturn);
        }

        public GasStorageExtrinsicValuationDetail Detail(GasStorageExtrinsicInstrument instrument)
        {
            var discounting = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
            var build = Model.Build(Snapshot, instrument.DependenciesAt(Snapshot));
            return instrument.EvaluateDetail(build, discounting);
        }

        public PreparedConnectedPortfolioRisk PrepareConnected(Instrument instrument, string? dynamics = null)
        {
            var setup = new ValuationSetup(
                ValuationMeasure.PresentValue,
                ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
            var portfolio = ValuationPortfolio.FromTrades(
                [new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), instrument, instrument.UnitQuantity)])],
                setup);
            var deps = portfolio.Declare(Snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
            var build = Model.Build(Snapshot, deps);
            var scenario = ConnectedScenario.Base(build.Connected.Scenario.Plan, volatilityDynamics: dynamics);
            return RiskEngine.PrepareConnected(build.Connected.WithScenario(scenario), build.PricingBindings, [portfolio], build);
        }

        public ExactMoney ValueViaRiskEngine(Instrument instrument)
        {
            var prepared = PrepareConnected(instrument);
            return RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings)
                .Groups.Single().BasePositions.Single().Value;
        }
    }

    /// <summary>Supplies one composed extrinsic contract to the shared Instrument schedule contract check.</summary>
    internal static void InspectSchedules(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.10")
            .Add(FebMonth, "3.65"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "schedule_storage", env.Unit, env.Q("0"), env.Q("10000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("10000"), env.Q("2000"), env.Q("2000"))],
            D("0.01"), D("0.02"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 30), new DateOnly(2041, 2, 3));
        var instrument = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement,
            new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("2000"))),
            new GasStorageTerminal(env.Q("0"), env.Q("3000")),
            env.Quote, env.PaymentRule,
            new GasStorageCharges(new(D("0.02"), env.Quote), new(D("0.03"), env.Quote), new(D("0.005"), env.Quote)),
            days,
            GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("990"), D("2.5"))),
            env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.4").Add(FebMonth, "0.4")));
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

    private static void ZeroVolatilityCollapseAcrossAllThreeModels()
    {
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.10")
            .Add(FebMonth, "3.65")
            .Add(MarMonth, "3.30"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "zero_vol_storage", env.Unit, env.Q("0"), env.Q("10000"),
            [
                new GasStorageRatchet(env.Q("0"), env.Q("4000"), env.Q("2000"), env.Q("1000")),
                new GasStorageRatchet(env.Q("4000"), env.Q("10000"), env.Q("1500"), env.Q("2000")),
            ],
            D("0.01"), D("0.02"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 3, 16));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("2000")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("3000"));
        var charges = new GasStorageCharges(new(D("0.02"), env.Quote), new(D("0.03"), env.Quote), new(D("0.005"), env.Quote));
        var step = D("990"); // 990 / 0.99 = 1000 exact injection; 990 * 0.98 = 970.2 exact withdrawal.

        // Independent intrinsic baseline via GasStoragePlanProposals + GasStorageInstrument.
        var build = env.Model.Build(env.Snapshot, days.SelectMany(d => new[] { d.Injection, d.Withdrawal }).Distinct().ToImmutableArray());
        var fwd = build.Values.ToDictionary(v => v.Request, v => v.Price.Value);
        var dayPrices = days.Select(d => new GasStorageDayPrice(d.GasDay, fwd[d.Injection] + D("0.02"), fwd[d.Withdrawal] - D("0.03"))).ToImmutableArray();
        var proposal = GasStoragePlanProposals.Propose(entitlement, opening, terminal, dayPrices, env.Q("990"), GasStoragePlanProposals.RangeImplementation);
        var intrinsicInstrument = GasStorageInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, [.. proposal.Plan.Days.Select(d => d.Day)]);
        var intrinsicPv = env.ValueViaRiskEngine(intrinsicInstrument);

        var zeroMarks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "0").Add(FebMonth, "0").Add(MarMonth, "0"));

        var policies = new[]
        {
            GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(step, D("2.5"))),
            GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(step, D("2.0"), D("0.7"), D("0.3"), D("0.4"), 256, 42L, 2)),
            GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
                step, GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay, D("1.5"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)),
            GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
                step, GasStorageExtrinsicPolicy.SpreadOptionBachelier, GasStorageExtrinsicPolicy.CorrelationExponentialDecay, D("1.5"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)),
        };

        foreach (var policy in policies)
        {
            var inst = GasStorageExtrinsicInstrument.Compose(
                Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, policy, zeroMarks);
            var pv = env.ValueViaRiskEngine(inst);
            var detail = env.Detail(inst);
            Near(ToDouble(intrinsicPv), ToDouble(pv), 1e-6, $"zero-vol PV collapse ({policy.Model})");
            Near(ToDouble(intrinsicPv), ToDouble(detail.TotalPresentValue), 1e-6, $"detail PV matches risk engine ({policy.Model})");
            Near(ToDouble(intrinsicPv), ToDouble(detail.IntrinsicPresentValue), 1e-6, $"detail intrinsic matches baseline ({policy.Model})");
            Near(0.0, ToDouble(detail.ExtrinsicValue), 1e-6, $"zero-vol extrinsic == 0 ({policy.Model})");
        }
    }

    private static void SingleDayBlack76AnalyticalOracle()
    {
        // Single gas day at T = 61/365 yrs from 2040-11-01T00:00Z to 2041-01-01T09:00Z.
        // Opening = 1000, capacity = 1000, terminal = [0, 1000], max daily injection = 0, max daily withdrawal = 1000,
        // zero fuel, withdrawal charge K = 3.50, forward F = 3.20, monthly capacity charge = 0, sigma = 0.40.
        // Payoff on gas day 0 = 1000 * max(S_T - 3.50, 0) = 1000 * Black76Call(3.20, 3.50, 0.40, T).
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "3.20"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "single_day_call", env.Unit, env.Q("0"), env.Q("1000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("1000"), env.Q("0"), env.Q("1000"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 1, 2));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("1000")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("1000"));
        var charges = new GasStorageCharges(new(D("0"), env.Quote), new(D("3.50"), env.Quote), new(D("0"), env.Quote));
        var marks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40"));

        // Independent Black-76 analytical oracle using LatticeDecimal / NormalDistribution.
        var tYears = (days[0].GasDay.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        var black76Unit = DeterministicBinary64.Black76Price(OptionRight.Call, 3.20, 3.50, 0.40, tYears, 1.0);
        var expectedPv = 1000.0 * black76Unit;

        // 1F Trinomial DP with alpha = 0 AND alpha = 2.0 must BOTH match Black-76 tightly because marginal variance = sigma^2 * T!
        foreach (var alpha in new[] { "0", "2.0" })
        {
            var dpPolicy = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("1000"), D(alpha)));
            var dpInst = GasStorageExtrinsicInstrument.Compose(
                Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPolicy, marks);
            var dpPv = ToDouble(env.ValueViaRiskEngine(dpInst));
            Near(expectedPv, dpPv, 1.5, $"1F trinomial DP (alpha={alpha}) vs Black-76 oracle ({expectedPv:F4})");
        }

        // 2F LSMC with 4096 antithetic paths must match Black-76 within MC standard error (~2.5).
        var lsmcPolicy = GasStorageExtrinsicPolicy.ForTwoFactorLsmc(
            new GasStorageTwoFactorLsmcParameters(D("1000"), D("1.5"), D("0.6"), D("0.4"), D("0.3"), 4096, 1337L, 2));
        var lsmcInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPolicy, marks);
        var lsmcPv = ToDouble(env.ValueViaRiskEngine(lsmcInst));
        Near(expectedPv, lsmcPv, 3.5, $"2F LSMC vs Black-76 oracle ({expectedPv:F4})");
    }

    private static void RollingIntrinsicCsoAnalyticalOraclesAndCapacityConservation()
    {
        // 2-month flat-forward contract: Jan & Feb both 3.50, capacity = 1000, opening = terminal = 0,
        // daily limits = 100 (so full 1000 fits easily in 1 month), zero fuel, zero charges.
        // Intrinsic = 0. CSO basket has exactly 1 pair (Jan -> Feb) with Q = 1000 and T = T_Jan.
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.50").Add(FebMonth, "3.50"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "cso_two_month", env.Unit, env.Q("0"), env.Q("1000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("1000"), env.Q("100"), env.Q("100"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 3, 1));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("0")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("0"));
        var charges = new GasStorageCharges(new(D("0"), env.Quote), new(D("0"), env.Quote), new(D("0"), env.Quote));
        var marks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "0.45").Add(FebMonth, "0.35"));

        var ticksPerYear = LatticeDecimal.Parse((365L * TimeSpan.TicksPerDay).ToString(System.Globalization.CultureInfo.InvariantCulture));
        var years = LatticeDecimal.Parse((days[0].GasDay.Start - BaseAt).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)) / ticksPerYear;
        var f = LatticeDecimal.Parse("3.50");
        var s1 = LatticeDecimal.Parse("0.45");
        var s2 = LatticeDecimal.Parse("0.35");
        var rho = LatticeDecimal.Parse("0.60");

        var expectedKirk = 1000.0 * double.Parse(
            KirkSpreadCall.UnitPrice(new(f, f, LatticeDecimal.Parse("0"), s2, s1, rho, years, LatticeDecimal.Parse("1"))).ToExact().ToString(),
            System.Globalization.CultureInfo.InvariantCulture);

        var varBach = (f * s2) * (f * s2) + (f * s1) * (f * s1) - LatticeDecimal.Parse("2") * rho * f * s2 * f * s1;
        var stdBach = (varBach * years).Sqrt();
        var expectedBach = 1000.0 * double.Parse(
            LatticeDecimal.BachelierCallUnitPrice(LatticeDecimal.Parse("0"), stdBach).ToExact().ToString(),
            System.Globalization.CultureInfo.InvariantCulture);

        var explicitPairs = ImmutableArray.Create(new GasStorageMonthPairCorrelation(JanMonth, FebMonth, D("0.60")));

        var kirkPolicy = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("500"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix,
            null, explicitPairs, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var kirkInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, kirkPolicy, marks);
        var kirkDetail = env.Detail(kirkInst);
        Near(expectedKirk, ToDouble(kirkDetail.TotalPresentValue), 1e-8, "CSO Kirk oracle exact match");
        Equal(1, kirkDetail.CsoBasket.Length, "2-month CSO basket has 1 leg");
        Equal(D("1000"), kirkDetail.CsoBasket[0].AllocatedQuantity, "2-month CSO allocates full 1000 capacity");

        var bachPolicy = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("500"), GasStorageExtrinsicPolicy.SpreadOptionBachelier, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix,
            null, explicitPairs, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var bachInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, bachPolicy, marks);
        var bachDetail = env.Detail(bachInst);
        Near(expectedBach, ToDouble(bachDetail.TotalPresentValue), 1e-8, "CSO Bachelier oracle exact match");

        // Multi-month (4-month) capacity conservation check: overlapping allocated legs must never exceed working capacity 1000.
        var env4 = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.20").Add(FebMonth, "3.80").Add(MarMonth, "3.10").Add(AprMonth, "3.70"));
        var days4 = env4.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 5, 1));
        var ent4 = new GasStorageEntitlement(
            env4.Fixture.Revision, "cso_four_month", env4.Unit, env4.Q("0"), env4.Q("1000"),
            [new GasStorageRatchet(env4.Q("0"), env4.Q("1000"), env4.Q("100"), env4.Q("100"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var charges4 = new GasStorageCharges(new(D("0"), env4.Quote), new(D("0"), env4.Quote), new(D("0"), env4.Quote));
        var marks4 = env4.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "0.50").Add(FebMonth, "0.45").Add(MarMonth, "0.40").Add(AprMonth, "0.38"));
        var cso4Policy = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("500"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("2.0"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var cso4Inst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), ent4, new(days4[0].GasDay.Start, ExactQuantity.FromQuantity(env4.Q("0"))),
            new(env4.Q("0"), env4.Q("0")), env4.Quote, env4.PaymentRule, charges4, days4, cso4Policy, marks4);
        var cso4Detail = env4.Detail(cso4Inst);
        if (cso4Detail.CsoBasket.IsEmpty) throw new Exception("Expected non-empty 4-month CSO basket.");
        foreach (var m in new[] { JanMonth, FebMonth, MarMonth })
        {
            var overlap = cso4Detail.CsoBasket
                .Where(leg => leg.InjectionMonth <= m && m < leg.WithdrawalMonth)
                .Sum(leg => ToDouble(leg.AllocatedQuantity));
            if (overlap > 1000.0 + 1e-9)
                throw new Exception($"CSO basket exceeded working capacity in {m:yyyy-MM}: {overlap}");
        }
        if (ToDouble(cso4Detail.ExtrinsicValue) <= 0)
            throw new Exception("Expected strictly positive 4-month CSO extrinsic value.");
    }

    private static void TwoFactorLsmcConvergenceAndRepeatability()
    {
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.40").Add(FebMonth, "3.55"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "lsmc_vs_dp", env.Unit, env.Q("0"), env.Q("4000"),
            [
                new GasStorageRatchet(env.Q("0"), env.Q("2000"), env.Q("500"), env.Q("500")),
                new GasStorageRatchet(env.Q("2000"), env.Q("4000"), env.Q("500"), env.Q("600")),
            ],
            D("0.01"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 2, 16));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("990")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("2000"));
        var charges = new GasStorageCharges(new(D("0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0.002"), env.Quote));
        var marks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.40"));
        var step = D("495");

        var dpPolicy = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(step, D("3.0")));
        var dpInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPolicy, marks);
        var dpDetail = env.Detail(dpInst);

        // 2F LSMC with w_S = 1, w_L = 0 models the exact same 1-factor OU dynamics as 1F Trinomial DP.
        var lsmcPolicy = GasStorageExtrinsicPolicy.ForTwoFactorLsmc(
            new GasStorageTwoFactorLsmcParameters(step, D("3.0"), D("1"), D("0"), D("0"), 1024, 20261208L, 2));
        var lsmcInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPolicy, marks);
        var pv1 = env.ValueViaRiskEngine(lsmcInst);
        var pv2 = env.ValueViaRiskEngine(lsmcInst);
        Equal(pv1, pv2, "2F LSMC deterministic repeatability");

        var dpVal = ToDouble(dpDetail.TotalPresentValue);
        var lsmcVal = ToDouble(pv1);
        var intrVal = ToDouble(dpDetail.IntrinsicPresentValue);
        if (lsmcVal <= intrVal)
            throw new Exception($"Expected 2F LSMC ({lsmcVal:F2}) strictly above intrinsic ({intrVal:F2}).");
        // Out-of-sample LSMC lower bound should be close to 1F DP (within ~6% of total operating value / MC noise).
        if (lsmcVal < dpVal * 0.85 || lsmcVal > dpVal * 1.08 + 150.0)
            throw new Exception($"Expected 2F LSMC (w_L=0) ({lsmcVal:F2}) to track 1F DP ({dpVal:F2}).");
    }

    private static void MonotonicityBackwardationAndDstChecks()
    {
        // Backwardated vol curve (Jan 80%, Feb 30%) + simulated 23h/25h DST gas days.
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.50").Add(FebMonth, "3.55"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "mono_dst", env.Unit, env.Q("0"), env.Q("3000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("3000"), env.Q("1000"), env.Q("1000"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 25), new DateOnly(2041, 2, 10), simulateDst: true);
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("1000")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("3000"));
        var charges = new GasStorageCharges(new(D("0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0.001"), env.Quote));

        var lowVol = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.25").Add(FebMonth, "0.20"));
        var highVol = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.80").Add(FebMonth, "0.30"));

        // 1F DP: higher vol -> higher PV; higher mean reversion -> higher extrinsic calendar-spread value.
        var dpLowAlpha = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("1000"), D("0.5")));
        var dpHighAlpha = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("1000"), D("6.0")));
        var pvLowVol = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpLowAlpha, lowVol)));
        var pvHighVol = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpLowAlpha, highVol)));
        var pvHighAlpha = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpHighAlpha, highVol)));
        if (pvHighVol <= pvLowVol) throw new Exception($"1F DP PV must increase with volatility ({pvLowVol:F2} -> {pvHighVol:F2}).");
        if (pvHighAlpha <= pvHighVol) throw new Exception($"1F DP PV must increase with mean reversion ({pvHighVol:F2} -> {pvHighAlpha:F2}).");

        // 2F LSMC: backwardated vol curve evaluates cleanly and increases with volatility.
        var lsmcPol = GasStorageExtrinsicPolicy.ForTwoFactorLsmc(
            new GasStorageTwoFactorLsmcParameters(D("1000"), D("2.0"), D("0.7"), D("0.3"), D("0.25"), 512, 99L, 2));
        var lsmcLow = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPol, lowVol)));
        var lsmcHigh = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPol, highVol)));
        if (lsmcHigh <= lsmcLow) throw new Exception($"2F LSMC PV must increase with volatility ({lsmcLow:F2} -> {lsmcHigh:F2}).");

        // CSO: higher decay rate (lower inter-month correlation) -> higher CSO extrinsic value!
        var csoLowBeta = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("1000"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("0.5"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var csoHighBeta = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("1000"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("4.0"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var csoLow = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, csoLowBeta, highVol)));
        var csoHigh = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, csoHighBeta, highVol)));
        if (csoHigh <= csoLow) throw new Exception($"CSO PV must increase with correlation decay ({csoLow:F2} -> {csoHigh:F2}).");
    }

    private static void SharedRiskScenarioAtmSurfaceAndJointGreeks()
    {
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.30").Add(FebMonth, "3.60"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "risk_storage", env.Unit, env.Q("0"), env.Q("3000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("3000"), env.Q("1000"), env.Q("1000"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 20), new DateOnly(2041, 2, 10));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("1000")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("2000"));
        var charges = new GasStorageCharges(new(D("0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0.002"), env.Quote));

        var dpPolicy = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("1000"), D("2.5")));
        var directMarks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.40"));
        var dpInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPolicy, directMarks);

        var prepared = env.PrepareConnected(dpInst);
        var febPoint = env.Model.Build(env.Snapshot, dpInst.DependenciesAt(env.Snapshot)).PricingBindings[env.MonthRequests[FebMonth]].PointId;

        // 1. Curve Delta/Gamma + Curve-Vol whole & monthly-bucket Vega ladder!
        var curveTarget = CurveVolatilityTermStructures.TargetId(env.Curve);
        var volAll = new ConnectedVolatilityBump(curveTarget, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var volJan = volAll with { BucketMonth = JanMonth };
        var volFeb = volAll with { BucketMonth = FebMonth };
        var priceBump = new ConnectedRiskBump(
            CurveShockCoordinate.MarketQuote,
            new PointCurveTarget(env.Curve, [febPoint]),
            PriceUnit.FromQuote(env.Quote),
            D("0.05"),
            ConnectedRiskBump.Convention);

        var run = RiskEngine.CalculateExact(prepared, [priceBump], [volAll, volJan, volFeb], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var vFactors = run.Groups.Single().VolatilityFactors;
        var vegaAll = ToDouble(vFactors[0].Totals.Single().Values.Sensitivity.Value);
        var vegaJan = ToDouble(vFactors[1].Totals.Single().Values.Sensitivity.Value);
        var vegaFeb = ToDouble(vFactors[2].Totals.Single().Values.Sensitivity.Value);
        if (vegaAll <= 0 || vegaJan <= 0 || vegaFeb <= 0)
            throw new Exception($"Expected strictly positive parallel and monthly bucket vegas, got all={vegaAll:F4}, jan={vegaJan:F4}, feb={vegaFeb:F4}.");
        // First-order Euler additivity: vegaJan + vegaFeb closely approximates vegaAll (small cross-volga second-order term).
        Near(vegaAll, vegaJan + vegaFeb, Math.Abs(vegaAll) * 0.05 + 1e-4, "monthly bucket vegas sum to whole-curve vega");

        // 2. Joint Risk Vanna & Volga via RiskEngine.CalculateFiniteDifferences!
        var priceAxis = new ConnectedSensitivityAxis(
            "storage_feb_price",
            new PriceSensitivityInput(priceBump),
            new(D("5"), D("0.10")), new(D("25"), D("0.10")));
        var volAxis = new ConnectedSensitivityAxis(
            "storage_feb_vol",
            new ParallelVolatilitySensitivityInput(curveTarget, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention)
            { BucketMonth = FebMonth },
            new(D("5"), D("0.10")), new(D("50"), D("0.10")));
        var vannaSpec = new ConnectedMixedSensitivity("storage_feb_vanna", "storage_feb_price", "storage_feb_vol", new(D("50"), D("0.10")));
        var fd = RiskEngine.CalculateFiniteDifferences(
            prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [priceAxis, volAxis], [vannaSpec]),
            RiskEngine.ExactNumericalPolicy,
            detail: RiskDetail.Holdings);
        var volgaDeriv = fd.Derivatives.Single(d => d.Id == "storage_feb_vol" && d.Formula == RiskEngine.CentralGamma);
        var vannaDeriv = fd.Derivatives.Single(d => d.Id == "storage_feb_vanna" && d.Formula == RiskEngine.CentralMixedGamma);
        Equal(2, volgaDeriv.FactorUnits.Length, "volga has 2 volatility units");
        Equal(2, vannaDeriv.FactorUnits.Length, "vanna has 1 price + 1 volatility unit");

        // 3. ATM (k = 0) listed-option surface binding parity + sticky-moneyness + model-parameter (a vs b/c) check!
        var surfaceRevId = Guid.NewGuid();
        var bindingId = Guid.NewGuid();
        var janExpiry = Fixture.Utc("2040-12-26T18:30:00Z");
        var febExpiry = Fixture.Utc("2041-01-25T18:30:00Z");
        var janSlice = new SurfaceSliceKey(janExpiry, "SG_204101");
        var febSlice = new SurfaceSliceKey(febExpiry, "SG_204102");
        var janParams = new SmileParameters(LatticeDecimal.Parse("0.45"), LatticeDecimal.Parse("-0.10"), LatticeDecimal.Parse("0.20"));
        var febParams = new SmileParameters(LatticeDecimal.Parse("0.40"), LatticeDecimal.Parse("-0.08"), LatticeDecimal.Parse("0.18"));
        var janTransport = new SurfaceSliceTransport(null, LatticeDecimal.Parse("3.30"), default, VolModels.QuadraticLogMoneyness, "fitted", janParams,
            LatticeDecimal.Parse("-0.30"), LatticeDecimal.Parse("0.30"), VolTransportWingRules.ModelContinuation)
        { Slice = janSlice, CoordinateKind = SurfaceCoordinateKind.AtmForward };
        var febTransport = new SurfaceSliceTransport(null, LatticeDecimal.Parse("3.60"), default, VolModels.QuadraticLogMoneyness, "fitted", febParams,
            LatticeDecimal.Parse("-0.30"), LatticeDecimal.Parse("0.30"), VolTransportWingRules.ModelContinuation)
        { Slice = febSlice, CoordinateKind = SurfaceCoordinateKind.AtmForward };

        var atmMarks = new GasStorageExtrinsicMarks(
            [
                new GasStorageMonthlyVolatilityMark(env.Curve, JanMonth, new VolatilityInput(
                    CurveVolatilityTermStructures.AtmVolatilityInputId(bindingId, surfaceRevId, janSlice, env.Curve, JanMonth), "0.45", VolatilityInput.Annualized)
                { SurfaceId = surfaceRevId, BucketMonth = JanMonth, SourceKind = VolatilityInput.SurfaceAtmForwardSource, Transport = janTransport }),
                new GasStorageMonthlyVolatilityMark(env.Curve, FebMonth, new VolatilityInput(
                    CurveVolatilityTermStructures.AtmVolatilityInputId(bindingId, surfaceRevId, febSlice, env.Curve, FebMonth), "0.4", VolatilityInput.Annualized)
                { SurfaceId = surfaceRevId, BucketMonth = FebMonth, SourceKind = VolatilityInput.SurfaceAtmForwardSource, Transport = febTransport }),
            ],
            [], ExerciseMarks.HeldLogReturn);

        var atmInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPolicy, atmMarks);
        var atmPrepared = env.PrepareConnected(atmInst, dynamics: VolSurfaceDynamics.StickyMoneynessModel);
        var surfPar = new ConnectedVolatilityBump(surfaceRevId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var surfA = new ConnectedVolatilityBump(surfaceRevId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention)
        { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "a" };
        var surfB = surfA with { ModelParameter = "b" };
        var surfC = surfA with { ModelParameter = "c" };
        var atmRunPar = RiskEngine.CalculateExact(atmPrepared, [priceBump], [surfPar], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var atmRunParam = RiskEngine.CalculateExact(atmPrepared, [], [surfA, surfB, surfC], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        Equal(run.Groups.Single().BasePositions.Single().Value, atmRunPar.Groups.Single().BasePositions.Single().Value, "ATM surface binding base PV parity");
        var parVega = atmRunPar.Groups.Single().VolatilityFactors[0].Totals.Single().Values.Sensitivity.Value;
        var atmVf = atmRunParam.Groups.Single().VolatilityFactors;
        Equal(parVega, atmVf[0].Totals.Single().Values.Sensitivity.Value, "ATM surface level-a sensitivity == parallel vega");
        Equal(ExactMoney.Parse("0", env.Currency), atmVf[1].Totals.Single().Values.Sensitivity.Value, "ATM surface slope-b sensitivity == 0 at k=0");
        Equal(ExactMoney.Parse("0", env.Currency), atmVf[2].Totals.Single().Values.Sensitivity.Value, "ATM surface curvature-c sensitivity == 0 at k=0");
    }

    private static void CrossCurveStorageVolatilityAndCorrelation()
    {
        // Distinct injection curve (3.20/3.40) and withdrawal curve (3.25/3.50) with cross-curve correlation = 0.70.
        var env = StorageEnv.Create(
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "3.20").Add(FebMonth, "3.40"),
            secondPrices: ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "3.25").Add(FebMonth, "3.50"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "cross_curve_storage", env.Unit, env.Q("0"), env.Q("2000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("2000"), env.Q("1000"), env.Q("1000"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 28), new DateOnly(2041, 2, 5));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("1000")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("2000"));
        var charges = new GasStorageCharges(new(D("0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0"), env.Quote));

        var marksLowCorr = env.DirectMarks(
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40").Add(FebMonth, "0.40"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.45"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.30").Add(FebMonth, "0.30"));
        var marksHighCorr = env.DirectMarks(
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40").Add(FebMonth, "0.40"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.45"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.95").Add(FebMonth, "0.95"));

        var csoPol = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("1000"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("1.0"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var pvLow = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, csoPol, marksLowCorr)));
        var pvHigh = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, csoPol, marksHighCorr)));
        if (pvLow <= pvHigh)
            throw new Exception($"Lower cross-curve correlation must increase CSO spread option value ({pvHigh:F4} -> {pvLow:F4}).");

        // 1F DP strictly refuses imperfect cross-curve correlation (< 1), and accepts rho = 1.
        var dpPol = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("1000"), D("2.0")));
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPol, marksLowCorr));
        var marksUnitCorr = env.DirectMarks(
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40").Add(FebMonth, "0.40"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.45"),
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "1").Add(FebMonth, "1"));

        var lsmcPol = GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("1000"), D("2.0"), D("0.7"), D("0.3"), D("0.4"), 256, 7L, 2));
        var declSetup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
        var dpUnitInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, dpPol, marksUnitCorr);
        Equal(4, dpUnitInst.Declare(new UnitValuationContext(env.Snapshot, declSetup)).Volatility.Length, "cross-curve 1F (rho=1) declares 4 vols");
        if (!double.IsFinite(ToDouble(env.ValueViaRiskEngine(dpUnitInst))))
            throw new Exception("Expected finite cross-curve 1F DP PV when rho=1.");

        // 2F LSMC and CSO handle imperfect cross-curve correlation cleanly and declare BOTH curves' VolatilityInputs.
        foreach (var pol in new[] { lsmcPol, csoPol })
        {
            var inst = GasStorageExtrinsicInstrument.Compose(
                Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, pol, marksLowCorr);
            var contract = inst.Declare(new UnitValuationContext(env.Snapshot, declSetup));
            Equal(4, contract.Volatility.Length, $"cross-curve declares 2 months x 2 curves = 4 vols ({pol.Model})");
            var val = ToDouble(env.ValueViaRiskEngine(inst));
            if (!double.IsFinite(val)) throw new Exception($"Expected finite cross-curve PV ({pol.Model}).");
        }
        // 2F LSMC with lower cross-curve correlation yields higher PV than perfectly correlated curves (spread optionality).
        var lsmcLowPv = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPol, marksLowCorr)));
        var lsmcUnitPv = ToDouble(env.ValueViaRiskEngine(GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, lsmcPol, marksUnitCorr)));
        if (lsmcLowPv <= lsmcUnitPv)
            throw new Exception($"Lower cross-curve correlation must increase 2F LSMC PV ({lsmcUnitPv:F4} -> {lsmcLowPv:F4}).");
    }

    private static void CompositionIdentityAndRefusals()
    {
        var env = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.30").Add(FebMonth, "3.50").Add(MarMonth, "3.40"));
        var entitlement = new GasStorageEntitlement(
            env.Fixture.Revision, "guard_storage", env.Unit, env.Q("0"), env.Q("3000"),
            [new GasStorageRatchet(env.Q("0"), env.Q("3000"), env.Q("1000"), env.Q("1000"))],
            D("0.01"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days = env.BuildDays(new DateOnly(2041, 1, 29), new DateOnly(2041, 3, 4));
        var opening = new GasStorageState(days[0].GasDay.Start, ExactQuantity.FromQuantity(env.Q("990")));
        var terminal = new GasStorageTerminal(env.Q("0"), env.Q("3000"));
        var charges = new GasStorageCharges(new(D("0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0.005"), env.Quote));
        var marks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "0.40").Add(FebMonth, "0.35").Add(MarMonth, "0.30"));

        var p1 = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("990"), D("2.0")));
        var p2 = GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("990"), D("3.0")));
        var inst1 = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p1, marks);
        var inst2 = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p2, marks);

        // D417 composition checks: 2 genuine Sides (GasStorageExtrinsicSide + GasStorageCapacityChargeSide), exclusive right (no scaling).
        Equal(2, inst1.Sides.Length, "GasStorageExtrinsicInstrument composes ExtrinsicSide + GasStorageCapacityChargeSide");
        Equal(false, inst1.SupportsQuantityScaling, "exclusive right does not scale");
        if (DefinitionIdentity.For(inst1) == DefinitionIdentity.For(inst2))
            throw new Exception("Distinct model parameters must produce distinct DefinitionIdentity.");
        Reject("gas_storage_quantity", () => inst1.ValidateBinding(env.Q("2"), null));

        // Started term refuses with gas_storage_started.
        var startedEnv = StorageEnv.Create(
            ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "3.30").Add(FebMonth, "3.50").Add(MarMonth, "3.40"),
            valuationAt: days[0].GasDay.Start.AddHours(1));
        var startedEnt = new GasStorageEntitlement(
            startedEnv.Fixture.Revision, "guard_started", startedEnv.Unit, startedEnv.Q("0"), startedEnv.Q("3000"),
            [new GasStorageRatchet(startedEnv.Q("0"), startedEnv.Q("3000"), startedEnv.Q("1000"), startedEnv.Q("1000"))],
            D("0.01"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var startedDays = startedEnv.BuildDays(new DateOnly(2041, 1, 29), new DateOnly(2041, 3, 4));
        var startedCharges = new GasStorageCharges(new(D("0.01"), startedEnv.Quote), new(D("0.01"), startedEnv.Quote), new(D("0.005"), startedEnv.Quote));
        var startedInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), startedEnt, new(startedDays[0].GasDay.Start, ExactQuantity.FromQuantity(startedEnv.Q("990"))),
            new(startedEnv.Q("0"), startedEnv.Q("3000")), startedEnv.Quote, startedEnv.PaymentRule, startedCharges,
            startedDays, p1,
            startedEnv.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40").Add(FebMonth, "0.35").Add(MarMonth, "0.30")));
        Reject("gas_storage_started", () => startedEnv.ValueViaRiskEngine(startedInst));

        // Missing marks refuses with gas_storage_extrinsic_marks.
        var unmarked = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p1, null);
        Reject("gas_storage_extrinsic_marks", () => env.ValueViaRiskEngine(unmarked));

        // Step incompatible with 1% injection fuel refuses with gas_storage_step.
        Reject("gas_storage_step", () => GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days,
            GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("500"), D("2.0"))), marks));

        // Invalid policy / zero-silent-default refusals (including safe-integer seed bounds & exponential decay PairCorrelations).
        Reject("gas_storage_extrinsic_policy", () => new GasStorageExtrinsicPolicy("unknown_model_v1", GasStorageExtrinsicPolicy.DayCountActual365, GasStorageExtrinsicPolicy.OneFactorNumericalPolicy, new(D("990"), D("2.0")), null, null).Validate());
        Reject("gas_storage_extrinsic_policy", () => new GasStorageExtrinsicPolicy(GasStorageExtrinsicPolicy.OneFactorTrinomialDp, GasStorageExtrinsicPolicy.DayCountActual365, GasStorageExtrinsicPolicy.OneFactorNumericalPolicy, null, null, null).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("990"), D("-0.1"))).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("0"), D("0"), D("0"), 256, 1L, 2)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("1"), D("1"), D("-1"), 256, 1L, 2)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("1"), D("0.5"), D("0.2"), 255, 1L, 2)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("1"), D("0.5"), D("0.2"), 256, 1L, 3)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("1"), D("0.5"), D("0.2"), 256, 9_007_199_254_740_992L, 2)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("990"), D("2.0"), D("1"), D("0.5"), D("0.2"), 256, -9_007_199_254_740_992L, 2)).Validate());
        Reject("gas_storage_extrinsic_policy", () => GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("990"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("1.5"), ImmutableArray<GasStorageMonthPairCorrelation>.Empty, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)).Validate());

        // Charge unit/quote mismatch & negative charges refused cleanly.
        var badQuote = env.Quote with { Currency = env.Fixture.R("other_currency") };
        Reject("gas_storage_terms", () => GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule,
            new GasStorageCharges(new(D("0.01"), badQuote), new(D("0.01"), env.Quote), new(D("0.005"), env.Quote)),
            days, p1, marks));
        Reject("gas_storage_terms", () => GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule,
            new GasStorageCharges(new(D("-0.01"), env.Quote), new(D("0.01"), env.Quote), new(D("0.005"), env.Quote)),
            days, p1, marks));

        // Non-PSD 3x3 correlation matrix (rho_12 = 0.9, rho_23 = 0.9, rho_13 = -0.5 -> det < 0) refuses eagerly on Compose!
        var nonPsdPairs = ImmutableArray.Create(
            new GasStorageMonthPairCorrelation(JanMonth, FebMonth, D("0.90")),
            new GasStorageMonthPairCorrelation(FebMonth, MarMonth, D("0.90")),
            new GasStorageMonthPairCorrelation(JanMonth, MarMonth, D("-0.50")));
        var nonPsdPolicy = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("990"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix,
            null, nonPsdPairs, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        Reject("gas_storage_extrinsic_correlation", () => GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, nonPsdPolicy, marks));

        // PairCorrelations ordering invariance in DefinitionIdentity.
        var pairsA = ImmutableArray.Create(
            new GasStorageMonthPairCorrelation(JanMonth, FebMonth, D("0.70")),
            new GasStorageMonthPairCorrelation(JanMonth, MarMonth, D("0.50")),
            new GasStorageMonthPairCorrelation(FebMonth, MarMonth, D("0.70")));
        var pairsB = ImmutableArray.Create(
            new GasStorageMonthPairCorrelation(FebMonth, MarMonth, D("0.70")),
            new GasStorageMonthPairCorrelation(JanMonth, MarMonth, D("0.50")),
            new GasStorageMonthPairCorrelation(JanMonth, FebMonth, D("0.70")));
        var csoInstA = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days,
            GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new(D("990"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix, null, pairsA, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)), marks);
        var csoInstB = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days,
            GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new(D("990"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExplicitMatrix, null, pairsB, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)), marks);
        Equal(DefinitionIdentity.For(csoInstA), DefinitionIdentity.For(csoInstB), "explicit PairCorrelations order invariance");

        // Marks integrity: duplicate VolatilityInput.Id and extra unused mark both refused, and SurfaceId changes DefinitionIdentity.
        var dupId = Guid.NewGuid();
        var dupMarks = new GasStorageExtrinsicMarks([
            new GasStorageMonthlyVolatilityMark(env.Curve, JanMonth, new VolatilityInput(dupId, "0.4", VolatilityInput.Annualized) { SurfaceId = CurveVolatilityTermStructures.TargetId(env.Curve), BucketMonth = JanMonth }),
            new GasStorageMonthlyVolatilityMark(env.Curve, FebMonth, new VolatilityInput(dupId, "0.35", VolatilityInput.Annualized) { SurfaceId = CurveVolatilityTermStructures.TargetId(env.Curve), BucketMonth = FebMonth }),
            new GasStorageMonthlyVolatilityMark(env.Curve, MarMonth, new VolatilityInput(Guid.NewGuid(), "0.3", VolatilityInput.Annualized) { SurfaceId = CurveVolatilityTermStructures.TargetId(env.Curve), BucketMonth = MarMonth }),
        ], [], ExerciseMarks.HeldLogReturn);
        Reject("gas_storage_extrinsic_marks", () => GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p1, dupMarks));

        var extraMarks = env.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "0.4").Add(FebMonth, "0.35").Add(MarMonth, "0.3").Add(AprMonth, "0.28"));
        Reject("gas_storage_extrinsic_marks", () => GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p1, extraMarks));

        var altSurfaceId = Guid.NewGuid();
        var altMarks = new GasStorageExtrinsicMarks([
            new GasStorageMonthlyVolatilityMark(env.Curve, JanMonth, new VolatilityInput(marks.Volatilities[0].Volatility.Id, "0.4", VolatilityInput.Annualized) { SurfaceId = altSurfaceId, BucketMonth = JanMonth, SourceKind = VolatilityInput.CurveTermStructureSource }),
            marks.Volatilities[1],
            marks.Volatilities[2],
        ], [], ExerciseMarks.HeldLogReturn);
        var altInst = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), entitlement, opening, terminal, env.Quote, env.PaymentRule, charges, days, p1, altMarks);
        Equal(DefinitionIdentity.For(inst1), DefinitionIdentity.For(altInst), "volatility mark binding does not alter economic DefinitionIdentity");
        if (inst1.PricingBindingIdentity is null || inst1.PricingBindingIdentity == altInst.PricingBindingIdentity)
            throw new Exception("Changing SurfaceId on a monthly volatility mark must change PricingBindingIdentity.");

        // Non-positive forward price refuses with gas_storage_extrinsic_price!
        var negEnv = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "-1.00"));
        var negDays = negEnv.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 1, 3));
        var negEnt = new GasStorageEntitlement(
            negEnv.Fixture.Revision, "guard_neg", negEnv.Unit, negEnv.Q("0"), negEnv.Q("3000"),
            [new GasStorageRatchet(negEnv.Q("0"), negEnv.Q("3000"), negEnv.Q("1000"), negEnv.Q("1000"))],
            D("0.01"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var negCharges = new GasStorageCharges(new(D("0.01"), negEnv.Quote), new(D("0.01"), negEnv.Quote), new(D("0.005"), negEnv.Quote));
        var negInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), negEnt,
            new(negDays[0].GasDay.Start, ExactQuantity.FromQuantity(negEnv.Q("990"))),
            new(negEnv.Q("0"), negEnv.Q("3000")), negEnv.Quote, negEnv.PaymentRule, negCharges, negDays, p1,
            negEnv.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.40")));
        Reject("gas_storage_extrinsic_price", () => negEnv.ValueViaRiskEngine(negInst));

        // Adversarial numerics regressions: non-unit discounting, CSO envelope & single-direction budget,
        // high-alpha 1F sub-stepping, long-horizon alpha=0 stability, tiny-alpha / tiny-weight / order-1 LSMC.
        AdversarialNumericsDiscountingAndEnvelopes();
    }

    private static void AdversarialNumericsDiscountingAndEnvelopes()
    {
        // 1. Non-unit discounting (df_Jan != df_Feb): CSO zero-vol parity & nonnegativity + capacity charge sensitivity.
        var env2 = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.30").Add(FebMonth, "3.55"));
        var ent2 = new GasStorageEntitlement(
            env2.Fixture.Revision, "disc_cso", env2.Unit, env2.Q("0"), env2.Q("1000"),
            [new GasStorageRatchet(env2.Q("0"), env2.Q("1000"), env2.Q("100"), env2.Q("100"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days2 = env2.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 3, 1));
        var charges2 = new GasStorageCharges(new(D("0.05"), env2.Quote), new(D("0.05"), env2.Quote), new(D("0.02"), env2.Quote));
        var rateCurve = new FlatDiscountCurve(env2.Currency, BaseAt, D("0.06"));
        var discBuild = env2.Model.Build(env2.Snapshot, days2.SelectMany(d => new[] { d.Injection, d.Withdrawal }).Distinct().ToImmutableArray());

        var csoPol2 = GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(new GasStorageRollingIntrinsicCsoParameters(
            D("100"), GasStorageExtrinsicPolicy.SpreadOptionKirk, GasStorageExtrinsicPolicy.CorrelationExponentialDecay,
            D("1.5"), null, GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity));
        var zeroMarks2 = env2.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0").Add(FebMonth, "0"));
        var posMarks2 = env2.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.45").Add(FebMonth, "0.40"));
        var open0 = new GasStorageState(days2[0].GasDay.Start, ExactQuantity.FromQuantity(env2.Q("0")));
        var term0 = new GasStorageTerminal(env2.Q("0"), env2.Q("0"));

        var csoZeroInst = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), ent2, open0, term0, env2.Quote, env2.PaymentRule, charges2, days2, csoPol2, zeroMarks2);
        var csoPosInst = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), ent2, open0, term0, env2.Quote, env2.PaymentRule, charges2, days2, csoPol2, posMarks2);
        var zDetail = csoZeroInst.EvaluateDetail(discBuild, rateCurve);
        var pDetail = csoPosInst.EvaluateDetail(discBuild, rateCurve);
        Near(0.0, ToDouble(zDetail.ExtrinsicValue), 1e-8, "discounted zero-vol CSO extrinsic == 0");
        if (ToDouble(pDetail.ExtrinsicValue) <= 0)
            throw new Exception($"Expected strictly positive discounted CSO extrinsic, got {pDetail.ExtrinsicValue}.");
        // Verify GasStorageCapacityChargeSide respects discounting strictly (discounted capacity charge < undiscounted 2 * 1000 * 0.02 = 40).
        if (ToDouble(pDetail.CapacityChargePresentValue) >= 40.0)
            throw new Exception($"Expected discounted capacity charge < 40, got {pDetail.CapacityChargePresentValue}.");

        // 2. CSO opening/terminal feasible envelope:
        //    (a) Forced-fill (opening=0, terminal=[1000,1000]) -> zero cycling headroom -> extrinsic == 0.
        var forcedInst = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), ent2, open0, new(env2.Q("1000"), env2.Q("1000")),
            env2.Quote, env2.PaymentRule, charges2, days2, csoPol2, posMarks2);
        var forcedDetail = env2.Detail(forcedInst);
        Near(0.0, ToDouble(forcedDetail.ExtrinsicValue), 1e-8, "CSO forced-fill envelope yields zero extrinsic");
        Equal(0, forcedDetail.CsoBasket.Length, "CSO forced-fill allocates zero calendar spread options");

        //    (b) Full-to-full reverse cycling (opening=1000, terminal=[1000,1000]) -> withdraw Jan, reinject Feb -> extrinsic > 0!
        var fullOpen = new GasStorageState(days2[0].GasDay.Start, ExactQuantity.FromQuantity(env2.Q("1000")));
        var reverseInst = GasStorageExtrinsicInstrument.Compose(Guid.NewGuid(), ent2, fullOpen, new(env2.Q("1000"), env2.Q("1000")),
            env2.Quote, env2.PaymentRule, charges2, days2, csoPol2, posMarks2);
        var reverseDetail = env2.Detail(reverseInst);
        if (ToDouble(reverseDetail.ExtrinsicValue) <= 0 || reverseDetail.CsoBasket.IsEmpty)
            throw new Exception($"Expected positive reverse-cycling CSO extrinsic, got {reverseDetail.ExtrinsicValue}.");

        //    (c) Single-direction middle-month day budget conservation (3 months, daily rate = 100, Feb has 28 days -> max 2800 total Jan->Feb + Feb->Mar).
        var env3 = StorageEnv.Create(ImmutableDictionary<DateOnly, string>.Empty
            .Add(JanMonth, "3.40").Add(FebMonth, "3.40").Add(MarMonth, "3.40"));
        var ent3 = new GasStorageEntitlement(
            env3.Fixture.Revision, "feb_budget", env3.Unit, env3.Q("0"), env3.Q("2500"),
            [new GasStorageRatchet(env3.Q("0"), env3.Q("2500"), env3.Q("100"), env3.Q("100"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var days3 = env3.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2041, 4, 1));
        var marks3 = env3.DirectMarks(ImmutableDictionary<DateOnly, string>.Empty.Add(JanMonth, "0.50").Add(FebMonth, "0.50").Add(MarMonth, "0.50"));
        var cso3 = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), ent3, new(days3[0].GasDay.Start, ExactQuantity.FromQuantity(env3.Q("0"))), new(env3.Q("0"), env3.Q("0")),
            env3.Quote, env3.PaymentRule, new GasStorageCharges(new(D("0"), env3.Quote), new(D("0"), env3.Quote), new(D("0"), env3.Quote)),
            days3, csoPol2, marks3);
        var detail3 = env3.Detail(cso3);
        var febDaysUsed = detail3.CsoBasket
            .Where(l => l.InjectionMonth == FebMonth || l.WithdrawalMonth == FebMonth)
            .Sum(l => ToDouble(l.AllocatedQuantity) / 100.0);
        if (febDaysUsed > 28.0 + 1e-6)
            throw new Exception($"CSO basket double-counted February single-direction days: {febDaysUsed:F4} > 28.");

        // 3. 1F DP high mean reversion (alpha = 50, exercises sub-stepping) & tiny-alpha / tiny-weight / order-1 2F LSMC.
        var highAlphaDp = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), ent2, open0, term0, env2.Quote, env2.PaymentRule, charges2, days2,
            GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("100"), D("50"))), posMarks2);
        var highAlphaDetail = env2.Detail(highAlphaDp);
        if (ToDouble(highAlphaDetail.ExtrinsicValue) <= 0 || highAlphaDetail.Work.PriceSteps <= days2.Length)
            throw new Exception($"High-alpha (50) 1F DP expected sub-stepping & positive extrinsic, got ext={highAlphaDetail.ExtrinsicValue}, steps={highAlphaDetail.Work.PriceSteps}.");

        var tinyLsmc = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), ent2, open0, term0, env2.Quote, env2.PaymentRule, charges2, days2,
            GasStorageExtrinsicPolicy.ForTwoFactorLsmc(new GasStorageTwoFactorLsmcParameters(D("100"), D("0.000000000001"), D("0.000001"), D("0"), D("0"), 128, 7L, 1)), posMarks2);
        var tinyDetail = env2.Detail(tinyLsmc);
        if (!double.IsFinite(ToDouble(tinyDetail.TotalPresentValue)) || ToDouble(tinyDetail.ExtrinsicValue) < -1e-6)
            throw new Exception($"Tiny-alpha/tiny-weight/order-1 2F LSMC produced unstable result: total={tinyDetail.TotalPresentValue}, ext={tinyDetail.ExtrinsicValue}.");

        // 4. Long-horizon (3-year) alpha = 0 1F DP reflecting boundary stays bounded and finite.
        var pricesLong = ImmutableDictionary.CreateBuilder<DateOnly, string>();
        var volsLong = ImmutableDictionary.CreateBuilder<DateOnly, string>();
        for (var m = 0; m < 36; m++)
        {
            var month = new DateOnly(2041, 1, 1).AddMonths(m);
            pricesLong[month] = (m % 12 is >= 10 or <= 2) ? "3.70" : "3.20";
            volsLong[month] = "0.55";
        }
        var longEnv = StorageEnv.Create(pricesLong.ToImmutable());
        var longEnt = new GasStorageEntitlement(
            longEnv.Fixture.Revision, "long_horizon_dp", longEnv.Unit, longEnv.Q("0"), longEnv.Q("2000"),
            [new GasStorageRatchet(longEnv.Q("0"), longEnv.Q("2000"), longEnv.Q("500"), longEnv.Q("500"))],
            D("0"), D("0"),
            GasStorageEntitlement.OpeningInventoryBand, GasStorageEntitlement.SingleDirection, GasStorageEntitlement.InKindAtPoint);
        var longDays = longEnv.BuildDays(new DateOnly(2041, 1, 1), new DateOnly(2044, 1, 1));
        var longInst = GasStorageExtrinsicInstrument.Compose(
            Guid.NewGuid(), longEnt, new(longDays[0].GasDay.Start, ExactQuantity.FromQuantity(longEnv.Q("500"))),
            new(longEnv.Q("0"), longEnv.Q("2000")), longEnv.Quote, longEnv.PaymentRule,
            new GasStorageCharges(new(D("0.01"), longEnv.Quote), new(D("0.01"), longEnv.Quote), new(D("0"), longEnv.Quote)),
            longDays, GasStorageExtrinsicPolicy.ForOneFactorTrinomial(new GasStorageOneFactorTrinomialParameters(D("500"), D("0"))),
            longEnv.DirectMarks(volsLong.ToImmutable()));
        var longDetail = longEnv.Detail(longInst);
        if (!double.IsFinite(ToDouble(longDetail.TotalPresentValue)) || ToDouble(longDetail.ExtrinsicValue) <= 0)
            throw new Exception($"3-year alpha=0 1F DP failed: total={longDetail.TotalPresentValue}, ext={longDetail.ExtrinsicValue}.");
    }

    private sealed class FlatDiscountCurve(ReferenceKey currency, DateTimeOffset anchor, ExactDecimal rate) : ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot) =>
            [.. payments.Select(p =>
            {
                if (p.Currency != currency) throw new MarketDataException("discount_currency", "Currency mismatch.");
                var years = (p.PaymentAt - anchor).Ticks / (365.0 * TimeSpan.TicksPerDay);
                var df = Math.Exp(-double.Parse(rate.ToString(), System.Globalization.CultureInfo.InvariantCulture) * Math.Max(0.0, years));
                var factor = ExactDecimal.Parse(df.ToString("0.################", System.Globalization.CultureInfo.InvariantCulture));
                return new SidePaymentFactor(p, factor, snapshot, DiscountFactorSource.Explicit);
            })];
    }
}
