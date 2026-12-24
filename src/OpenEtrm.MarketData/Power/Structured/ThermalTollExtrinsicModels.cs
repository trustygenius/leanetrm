using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>
/// Explicit model parameters for the 1-factor forward-calibrated arithmetic OU (Hull-White)
/// spark-spread trinomial lattice DP thermal tolling model (D512 Increment 8 Slice 8C / D577).
/// </summary>
[EconomicDefinition("thermal_toll_1f_spark_lattice_dp_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollOneFactorSparkLatticeParameters(
    [property: IdentityField] ExactDecimal MeanReversionRate,
    [property: IdentityField] int DispatchLevels)
{
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");
    public const int MinDispatchLevels = 2;
    public const int MaxDispatchLevels = 9;

    public void Validate()
    {
        if (MeanReversionRate.CompareTo(default) < 0 || MeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Spark-spread mean reversion rate must be between 0 and 50 per year.");
        if (DispatchLevels < MinDispatchLevels || DispatchLevels > MaxDispatchLevels)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                $"Dispatch output levels must be an integer between {MinDispatchLevels} and {MaxDispatchLevels}.");
    }
}

/// <summary>
/// Explicit model parameters for the 2-factor correlated power and fuel recombining lattice DP
/// thermal tolling model with exact Fréchet-Hoeffding 3x3 coupling (D512 Increment 8 Slice 8C / D577).
/// </summary>
[EconomicDefinition("thermal_toll_2f_lattice_dp_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollTwoFactorLatticeParameters(
    [property: IdentityField] ExactDecimal PowerMeanReversionRate,
    [property: IdentityField] ExactDecimal FuelMeanReversionRate,
    [property: IdentityField] int DispatchLevels)
{
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");
    public const int MinDispatchLevels = 2;
    public const int MaxDispatchLevels = 9;

    public void Validate()
    {
        if (PowerMeanReversionRate.CompareTo(default) < 0 || PowerMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Power mean reversion rate must be between 0 and 50 per year.");
        if (FuelMeanReversionRate.CompareTo(default) < 0 || FuelMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Fuel mean reversion rate must be between 0 and 50 per year.");
        if (DispatchLevels < MinDispatchLevels || DispatchLevels > MaxDispatchLevels)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                $"Dispatch output levels must be an integer between {MinDispatchLevels} and {MaxDispatchLevels}.");
    }
}

/// <summary>
/// Explicit model parameters for the 2-factor correlated power and fuel deterministic-seed
/// antithetic Least-Squares Monte Carlo thermal tolling model (D512 Increment 8 Slice 8C / D577).
/// </summary>
[EconomicDefinition("thermal_toll_2f_lsmc_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ThermalTollTwoFactorLsmcParameters(
    [property: IdentityField] ExactDecimal PowerMeanReversionRate,
    [property: IdentityField] ExactDecimal FuelMeanReversionRate,
    [property: IdentityField] int DispatchLevels,
    [property: IdentityField] int PathCount,
    long Seed,
    [property: IdentityField] int BasisOrder)
{
    [IdentityField] public string SeedText => Seed.ToString(CultureInfo.InvariantCulture);
    public const int MinDispatchLevels = 2;
    public const int MaxDispatchLevels = 9;
    public const int MinPaths = 64;
    public const int MaxPaths = 16_384;
    public const long MinSeed = -9_007_199_254_740_991L;
    public const long MaxSeed = 9_007_199_254_740_991L;
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");

    public void Validate()
    {
        if (PowerMeanReversionRate.CompareTo(default) < 0 || PowerMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Power mean reversion rate must be between 0 and 50 per year.");
        if (FuelMeanReversionRate.CompareTo(default) < 0 || FuelMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Fuel mean reversion rate must be between 0 and 50 per year.");
        if (DispatchLevels < MinDispatchLevels || DispatchLevels > MaxDispatchLevels)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                $"Dispatch output levels must be an integer between {MinDispatchLevels} and {MaxDispatchLevels}.");
        if (PathCount < MinPaths || PathCount > MaxPaths || (PathCount & 1) != 0)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                $"Path count must be an even integer between {MinPaths} and {MaxPaths} for exact antithetic pairing.");
        if (Seed < MinSeed || Seed > MaxSeed)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Deterministic RNG seed must be an exact safe integer within [-9007199254740991, 9007199254740991].");
        if (BasisOrder is not (1 or 2))
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                "Regression basis order must be explicitly 1 (linear) or 2 (quadratic).");
    }
}

/// <summary>
/// Explicit versioned stochastic valuation policy for a thermal power tolling contract
/// (D512 Increment 8 Slice 8C / D577). Zero silent defaults: callers must explicitly select
/// one of the three stochastic models and its complete parameter block.
/// </summary>
[EconomicDefinition("thermal_toll_extrinsic_policy_v1")]
public sealed record ThermalTollExtrinsicPolicy(
    [property: IdentityField] string Model,
    [property: IdentityField] string DayCount,
    [property: IdentityField] string NumericalPolicy,
    [property: IdentityField] ThermalTollOneFactorSparkLatticeParameters? OneFactorSparkLattice,
    [property: IdentityField] ThermalTollTwoFactorLatticeParameters? TwoFactorLattice,
    [property: IdentityField] ThermalTollTwoFactorLsmcParameters? TwoFactorLsmc)
{
    public const string SuppliedPlan = "thermal_toll_supplied_plan_v1";
    public const string OneFactorSparkLatticeDp = "thermal_toll_1f_spark_lattice_dp_v1";
    public const string TwoFactorLatticeDp = "thermal_toll_2f_lattice_dp_v1";
    public const string TwoFactorLsmcModel = "thermal_toll_2f_lsmc_v1";

    public const string DayCountActual365 = OptionNumericalPolicies.ActualOver365FixedInstant;
    public const string OneFactorSparkNumericalPolicy = "thermal_toll_1f_spark_lattice_dp_exact_v1";
    public const string TwoFactorLatticeNumericalPolicy = "thermal_toll_2f_lattice_dp_exact_v1";
    public const string TwoFactorLsmcNumericalPolicy = "thermal_toll_2f_lsmc_antithetic_v1";

    public static readonly ImmutableArray<string> SupportedExtrinsicModels =
        [TwoFactorLatticeDp, TwoFactorLsmcModel, OneFactorSparkLatticeDp];

    public static ThermalTollExtrinsicPolicy ForOneFactorSparkLattice(ThermalTollOneFactorSparkLatticeParameters parameters) =>
        new(OneFactorSparkLatticeDp, DayCountActual365, OneFactorSparkNumericalPolicy, parameters, null, null);

    public static ThermalTollExtrinsicPolicy ForTwoFactorLattice(ThermalTollTwoFactorLatticeParameters parameters) =>
        new(TwoFactorLatticeDp, DayCountActual365, TwoFactorLatticeNumericalPolicy, null, parameters, null);

    public static ThermalTollExtrinsicPolicy ForTwoFactorLsmc(ThermalTollTwoFactorLsmcParameters parameters) =>
        new(TwoFactorLsmcModel, DayCountActual365, TwoFactorLsmcNumericalPolicy, null, null, parameters);

    public int DispatchLevels => Model switch
    {
        OneFactorSparkLatticeDp => OneFactorSparkLattice!.DispatchLevels,
        TwoFactorLatticeDp => TwoFactorLattice!.DispatchLevels,
        TwoFactorLsmcModel => TwoFactorLsmc!.DispatchLevels,
        _ => throw new MarketDataException("thermal_toll_extrinsic_policy", "Select a supported stochastic thermal tolling model explicitly.")
    };

    public void Validate()
    {
        if (DayCount != DayCountActual365)
            throw new MarketDataException("thermal_toll_extrinsic_policy",
                $"Select the supported day-count convention explicitly ({DayCountActual365}).");
        switch (Model)
        {
            case OneFactorSparkLatticeDp:
                if (NumericalPolicy != OneFactorSparkNumericalPolicy || OneFactorSparkLattice is null || TwoFactorLattice is not null || TwoFactorLsmc is not null)
                    throw new MarketDataException("thermal_toll_extrinsic_policy",
                        "1-factor spark-spread lattice DP requires its exact numerical policy and only its own parameter block.");
                OneFactorSparkLattice.Validate();
                break;
            case TwoFactorLatticeDp:
                if (NumericalPolicy != TwoFactorLatticeNumericalPolicy || TwoFactorLattice is null || OneFactorSparkLattice is not null || TwoFactorLsmc is not null)
                    throw new MarketDataException("thermal_toll_extrinsic_policy",
                        "2-factor correlated lattice DP requires its exact numerical policy and only its own parameter block.");
                TwoFactorLattice.Validate();
                break;
            case TwoFactorLsmcModel:
                if (NumericalPolicy != TwoFactorLsmcNumericalPolicy || TwoFactorLsmc is null || OneFactorSparkLattice is not null || TwoFactorLattice is not null)
                    throw new MarketDataException("thermal_toll_extrinsic_policy",
                        "2-factor antithetic LSMC requires its exact numerical policy and only its own parameter block.");
                TwoFactorLsmc.Validate();
                break;
            default:
                throw new MarketDataException("thermal_toll_extrinsic_policy",
                    "Select a supported stochastic thermal tolling valuation model explicitly.");
        }
    }
}

/// <summary>One monthly curve/surface volatility input bound to extrinsic thermal tolling valuation.</summary>
[EconomicDefinition("thermal_toll_vol_mark_v1")]
public sealed record ThermalTollMonthlyVolatilityMark(
    [property: IdentityField] CurveKey Curve,
    [property: IdentityField] DateOnly Month,
    VolatilityInput Volatility)
{
    [IdentityField] public Guid VolatilityId => Volatility.Id;
    [IdentityField] public string VolatilityValue => Volatility.Value;
    [IdentityField] public string VolatilityConvention => Volatility.Convention;
    [IdentityField] public string? VolatilitySourceKind => Volatility.SourceKind;
    [IdentityField] public Guid? VolatilitySurfaceId => Volatility.SurfaceId;
    [IdentityField] public DateOnly? VolatilityBucketMonth => Volatility.BucketMonth;
    [IdentityField] public string? VolatilityTransportCanonical => CanonicalTransport(Volatility.Transport);

    private static string? CanonicalTransport(SurfaceSliceTransport? t)
    {
        if (t is null) return null;
        static string FormatParams(SmileParameters? p) =>
            p is null ? "" : $"a={p.A},b={p.B},c={p.C},rho={p.Rho},m={p.M},sigma={p.Sigma}";
        static string FormatEndpoint(SurfaceTimeBracketEndpoint e) =>
            $"[{e.Slice.ExpiryAt.UtcDateTime:O},{e.Slice.UnderlyingCode},{e.YearFraction},{e.BaseVolatility},{e.ExpiryStatus},{FormatParams(e.Parameters)},{e.MinFittedLogMoneyness},{e.MaxFittedLogMoneyness}]";
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            underlying = t.Underlying is null ? null : DefinitionIdentity.CanonicalTerm(t.Underlying),
            baseFutures = t.BaseFutures.ToString(),
            strike = t.Strike.ToString(),
            modelId = t.ModelId,
            expiryStatus = t.ExpiryStatus,
            parameters = FormatParams(t.Parameters),
            minK = t.MinFittedLogMoneyness?.ToString(),
            maxK = t.MaxFittedLogMoneyness?.ToString(),
            wingRule = t.WingRule,
            sliceExpiry = t.Slice?.ExpiryAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            sliceUnderlying = t.Slice?.UnderlyingCode,
            coordinateKind = (int)t.CoordinateKind,
            yearFraction = t.YearFraction?.ToString(),
            timeBracket = t.TimeBracket is null
                ? null
                : $"{FormatEndpoint(t.TimeBracket.First)}|{FormatEndpoint(t.TimeBracket.Second)}|{t.TimeBracket.TargetYearFraction}"
        });
    }
}

/// <summary>One power-fuel cross-curve monthly correlation mark required for extrinsic thermal tolling valuation.</summary>
[EconomicDefinition("thermal_toll_corr_mark_v1")]
public sealed record ThermalTollCrossCurveCorrelationMark(
    [property: IdentityField] CurveKey FirstCurve,
    [property: IdentityField] CurveKey SecondCurve,
    [property: IdentityField] DateOnly Month,
    string Correlation,
    [property: IdentityField] Guid MarkId)
{
    [IdentityField] public string NormalizedCorrelation => LatticeDecimal.Parse(Correlation).ToString();
}

/// <summary>Bound power/fuel monthly volatility and power-fuel correlation marks for extrinsic thermal tolling.</summary>
[EconomicDefinition("thermal_toll_extrinsic_marks_v1")]
public sealed record ThermalTollExtrinsicMarks(
    ImmutableArray<ThermalTollMonthlyVolatilityMark> Volatilities,
    ImmutableArray<ThermalTollCrossCurveCorrelationMark> Correlations,
    [property: IdentityField] string Convention)
{
    [IdentityField]
    public ImmutableArray<ThermalTollMonthlyVolatilityMark> OrderedVolatilities =>
        Volatilities.IsDefault
            ? []
            : [.. Volatilities
                .OrderBy(v => DefinitionIdentity.CanonicalTerm(v.Curve), StringComparer.Ordinal)
                .ThenBy(v => v.Month)];

    [IdentityField]
    public ImmutableArray<ThermalTollCrossCurveCorrelationMark> OrderedCorrelations =>
        Correlations.IsDefault
            ? []
            : [.. Correlations
                .Select(c => CompareCurves(c.FirstCurve, c.SecondCurve) <= 0 ? c : c with { FirstCurve = c.SecondCurve, SecondCurve = c.FirstCurve })
                .OrderBy(c => DefinitionIdentity.CanonicalTerm(c.FirstCurve), StringComparer.Ordinal)
                .ThenBy(c => DefinitionIdentity.CanonicalTerm(c.SecondCurve), StringComparer.Ordinal)
                .ThenBy(c => c.Month)];

    internal static int CompareCurves(CurveKey a, CurveKey b)
    {
        var cmp = string.CompareOrdinal(a.Code, b.Code);
        return cmp != 0 ? cmp : string.CompareOrdinal(DefinitionIdentity.CanonicalTerm(a), DefinitionIdentity.CanonicalTerm(b));
    }

    internal static (CurveKey First, CurveKey Second) CanonicalPair(CurveKey a, CurveKey b) =>
        CompareCurves(a, b) <= 0 ? (a, b) : (b, a);

    internal (ImmutableDictionary<(CurveKey Curve, DateOnly Month), VolatilityInput> Vols,
        ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal> Corrs)
        Require(ImmutableArray<ThermalTollExtrinsicIntervalSpec> intervals)
    {
        static bool ValidCurve(CurveKey c) =>
            c.Revision.CatalogId != Guid.Empty && c.Revision.RevisionId != Guid.Empty && !string.IsNullOrWhiteSpace(c.Code);

        if (Convention != ExerciseMarks.HeldLogReturn || Volatilities.IsDefaultOrEmpty || Correlations.IsDefaultOrEmpty)
            throw new MarketDataException("thermal_toll_extrinsic_marks",
                "Extrinsic thermal tolling requires monthly power and fuel curve volatility marks and power-fuel correlation marks under curve_marks_log_return_held_v1.");

        var vols = ImmutableDictionary.CreateBuilder<(CurveKey, DateOnly), VolatilityInput>();
        var seenVolIds = new HashSet<Guid>();
        foreach (var item in Volatilities)
        {
            if (item is null || !ValidCurve(item.Curve) || item.Volatility is null || item.Volatility.Id == Guid.Empty || item.Month.Day != 1)
                throw new MarketDataException("thermal_toll_extrinsic_marks", "Supply valid first-of-month power and fuel volatility inputs.");
            if (item.Volatility.BucketMonth is { } bm && bm != item.Month)
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Volatility bucket month ({bm:yyyy-MM}) does not match delivery month ({item.Month:yyyy-MM}) for '{item.Curve.Code}'.");
            if (!seenVolIds.Add(item.Volatility.Id))
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Duplicate volatility input identifier for curve '{item.Curve.Code}' in {item.Month:yyyy-MM}.");
            if (!vols.TryAdd((item.Curve, item.Month), item.Volatility))
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Duplicate volatility mark for curve '{item.Curve.Code}' in {item.Month:yyyy-MM}.");
        }

        var requiredVols = new HashSet<(CurveKey Curve, DateOnly Month)>();
        var requiredCorrs = new HashSet<(CurveKey First, CurveKey Second, DateOnly Month)>();
        foreach (var row in intervals)
        {
            var month = new DateOnly(row.Interval.OperatingDate.Year, row.Interval.OperatingDate.Month, 1);
            requiredVols.Add((row.Power.Curve, month));
            requiredVols.Add((row.Fuel.Curve, month));
            if (row.Power.Curve == row.Fuel.Curve)
                throw new MarketDataException("thermal_toll_extrinsic_terms",
                    "Thermal tolling requires distinct power and fuel projection curves.");
            var (first, second) = CanonicalPair(row.Power.Curve, row.Fuel.Curve);
            requiredCorrs.Add((first, second, month));
        }

        foreach (var req in requiredVols)
        {
            if (!vols.ContainsKey(req))
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Missing curve volatility mark for '{req.Curve.Code}' in {req.Month:yyyy-MM}.");
        }
        if (vols.Count != requiredVols.Count)
            throw new MarketDataException("thermal_toll_extrinsic_marks",
                "Supply volatility marks only for the exact power/fuel curves and delivery months used by the thermal toll.");

        var one = LatticeDecimal.Parse("1");
        var minusOne = LatticeDecimal.Parse("-1");
        var corrs = ImmutableDictionary.CreateBuilder<(CurveKey, CurveKey, DateOnly), LatticeDecimal>();
        foreach (var c in Correlations)
        {
            if (c is null || !ValidCurve(c.FirstCurve) || !ValidCurve(c.SecondCurve) || c.FirstCurve == c.SecondCurve ||
                c.Month.Day != 1 || c.MarkId == Guid.Empty)
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    "Supply valid first-of-month power-fuel cross-curve correlation marks.");
            LatticeDecimal rho;
            try { rho = LatticeDecimal.Parse(c.Correlation); }
            catch (MarketDataException)
            {
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    "Power-fuel correlation marks must be exact decimals in [-1, 1].");
            }
            if (rho.CompareTo(minusOne) < 0 || rho.CompareTo(one) > 0)
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    "Power-fuel correlation marks must lie in [-1, 1].");
            var (first, second) = CanonicalPair(c.FirstCurve, c.SecondCurve);
            if (!corrs.TryAdd((first, second, c.Month), rho))
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Duplicate correlation mark for ({first.Code}, {second.Code}) in {c.Month:yyyy-MM}.");
        }

        foreach (var req in requiredCorrs)
        {
            if (!corrs.ContainsKey(req))
                throw new MarketDataException("thermal_toll_extrinsic_marks",
                    $"Missing power-fuel correlation mark for ({req.First.Code}, {req.Second.Code}) in {req.Month:yyyy-MM}.");
        }
        if (corrs.Count != requiredCorrs.Count)
            throw new MarketDataException("thermal_toll_extrinsic_marks",
                "Supply power-fuel correlation marks only for the exact curve pairs and delivery months used by the thermal toll.");

        return (vols.ToImmutable(), corrs.ToImmutable());
    }
}

/// <summary>One native delivery interval in an extrinsic thermal tolling contract.</summary>
[EconomicDefinition("thermal_toll_extrinsic_interval_spec_v1")]
public sealed record ThermalTollExtrinsicIntervalSpec(
    [property: IdentityField] DeliveryInterval Interval,
    [property: IdentityField] Quantity Available,
    [property: IdentityField] CurveRequest Power,
    [property: IdentityField] CurveRequest Fuel,
    [property: IdentityField] DateTimeOffset PowerPaymentAt,
    [property: IdentityField] ValueTimingKind PowerPaymentTiming,
    [property: IdentityField] DateTimeOffset FuelPaymentAt,
    [property: IdentityField] ValueTimingKind FuelPaymentTiming);

/// <summary>The holder controls dispatch. The writer owes the same performance and takes the opposite cash flows.</summary>
public enum ThermalTollPerspective { Holder = 1, Writer = 2 }

/// <summary>One full fee per operating month touched by the right, including partial months and outages.</summary>
public sealed record ThermalTollMonthlyCapacityFee(Money Amount, PaymentRule Payment)
{
    // Use the native operating calendar even when the UTC month changes mid-day.
    public static IEnumerable<DeliveryInterval> BillingIntervals(IEnumerable<DeliveryInterval> grid) =>
        grid.DistinctBy(i => (i.OperatingDate.Year, i.OperatingDate.Month));

    internal IEnumerable<ThermalTollFixedFeeItem> Payments(IEnumerable<DeliveryInterval> grid, ReferenceKey currency)
    {
        if (Amount is null || Amount.Currency != currency || Amount.Amount.Sign < 0 || Payment is null)
            throw new MarketDataException("thermal_toll_extrinsic_terms",
                "Supply a nonnegative monthly capacity fee in the toll currency and an explicit payment rule.");

        foreach (var interval in BillingIntervals(grid))
        {
            var month = new DateOnly(interval.OperatingDate.Year, interval.OperatingDate.Month, 1);
            var date = Payment.Generate(month, month.AddMonths(1)).Date;
            yield return new("capacity_fee", ExactDecimal.Parse("-1"), Amount.Amount,
                PaymentDatePolicy.Start(date), ValueTimingKind.UtcPaymentDay);
        }
    }
}

/// <summary>One fixed toll payment with its sign from the holder's perspective.</summary>
[EconomicDefinition("thermal_toll_fixed_fee_item_v1")]
public sealed record ThermalTollFixedFeeItem(
    [property: IdentityField] string Name,
    [property: IdentityField] ExactDecimal Coefficient,
    [property: IdentityField] ExactDecimal Amount,
    [property: IdentityField] DateTimeOffset PaymentAt,
    [property: IdentityField] ValueTimingKind Timing);

/// <summary>Expected interval-level dispatch and market summary from extrinsic thermal tolling valuation.</summary>
public sealed record ThermalTollExpectedInterval(
    DeliveryInterval Interval,
    ExactDecimal ExpectedOutputMw,
    ExactDecimal ExpectedEnergyMwh,
    ExactDecimal ExpectedFuel,
    ExactDecimal ExpectedOnlineProbability,
    ExactDecimal ExpectedStartProbability,
    ExactDecimal AvailableMw,
    ExactDecimal ForwardPowerPrice,
    ExactDecimal ForwardFuelPrice,
    ExactDecimal ForwardSparkSpread,
    ExactDecimal PowerVolatility,
    ExactDecimal FuelVolatility,
    ExactDecimal PowerFuelCorrelation);

/// <summary>Deterministic numerical work and state-space counters for extrinsic thermal tolling.</summary>
public sealed record ThermalTollExtrinsicWork(
    int Intervals,
    int DispatchLevels,
    int PeakPhysicalStates,
    int TotalPhysicalStates,
    int LatticeEpochs,
    int LeadQuadratureNodes,
    int MaxMarketNodesPerEpoch,
    long TotalEvaluatedStates,
    int PathCount,
    int BasisOrder);

/// <summary>Full valuation detail returned for interactive comparison and active extrinsic thermal toll reads.</summary>
public sealed record ThermalTollExtrinsicValuationDetail(
    string Model,
    ExactMoney TotalPresentValue,
    ExactMoney IntrinsicPresentValue,
    ExactMoney ExtrinsicValue,
    ExactMoney SuppliedPlanPresentValue,
    ExactMoney AccessFeePresentValue,
    ExactMoney OperatingPresentValue,
    ExactMoney IntrinsicOperatingPresentValue,
    ExactDecimal ExpectedTotalEnergyMwh,
    ExactDecimal ExpectedTotalFuel,
    ExactDecimal ExpectedTotalStarts,
    ImmutableArray<ThermalTollExpectedInterval> ExpectedIntervals,
    ThermalTollExtrinsicWork Work);
