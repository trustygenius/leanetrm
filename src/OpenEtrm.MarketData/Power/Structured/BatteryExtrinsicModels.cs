using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Power.Structured;

/// <summary>
/// Explicit cycling degradation / cell-wear policy for extrinsic battery storage optimization
/// (D512 Increment 8 Slice 8D / D579). Zero silent defaults: callers must explicitly select
/// either <see cref="None"/> or <see cref="LinearThroughput"/> with complete cost, basis and
/// valuation-treatment settings.
/// </summary>
[EconomicDefinition("battery_degradation_policy_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryDegradationPolicy(
    [property: IdentityField] string Mode,
    [property: IdentityField] ExactDecimal? CostPerMwh,
    [property: IdentityField] string? Basis,
    [property: IdentityField] string? ValuationMode)
{
    public const string None = "none_v1";
    public const string LinearThroughput = "linear_throughput_v1";

    public const string BasisGridThroughput = "grid_charge_plus_discharge";
    public const string BasisDischargedEnergy = "discharged_energy";
    public const string BasisFullCycleEquivalent = "full_cycle_equivalent";

    public const string ValuationDeductFromPv = "deduct_from_pv";
    public const string ValuationDispatchHurdleOnly = "dispatch_hurdle_only";

    public static readonly ExactDecimal MaxCostPerMwh = ExactDecimal.Parse("10000");

    public static BatteryDegradationPolicy NoDegradation() =>
        new(None, null, null, null);

    public static BatteryDegradationPolicy Linear(
        ExactDecimal costPerMwh,
        string basis,
        string valuationMode) =>
        new(LinearThroughput, costPerMwh, basis, valuationMode);

    public void Validate()
    {
        switch (Mode)
        {
            case None:
                if (CostPerMwh is not null || Basis is not null || ValuationMode is not null)
                    throw new MarketDataException("battery_extrinsic_policy",
                        "No-degradation policy must omit costPerMwh, basis and valuationMode.");
                break;
            case LinearThroughput:
                if (CostPerMwh is not { } cost || cost.CompareTo(default) < 0 || cost.CompareTo(MaxCostPerMwh) > 0)
                    throw new MarketDataException("battery_extrinsic_policy",
                        "Linear cycling degradation requires an explicit costPerMwh between 0 and 10,000.");
                if (Basis is not (BasisGridThroughput or BasisDischargedEnergy or BasisFullCycleEquivalent))
                    throw new MarketDataException("battery_extrinsic_policy",
                        "Select an explicit cycling degradation basis (grid_charge_plus_discharge, discharged_energy or full_cycle_equivalent).");
                if (ValuationMode is not (ValuationDeductFromPv or ValuationDispatchHurdleOnly))
                    throw new MarketDataException("battery_extrinsic_policy",
                        "Select an explicit cycling degradation valuation treatment (deduct_from_pv or dispatch_hurdle_only).");
                break;
            default:
                throw new MarketDataException("battery_extrinsic_policy",
                    "Select an explicit battery cycling degradation policy (none_v1 or linear_throughput_v1).");
        }
    }
}

/// <summary>
/// Explicit model parameters for the 1-factor forward-calibrated arithmetic OU (Hull-White)
/// trinomial lattice DP battery optimization model (D512 Increment 8 Slice 8D / D579).
/// </summary>
[EconomicDefinition("battery_1f_ou_lattice_dp_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryOneFactorOuLatticeParameters(
    [property: IdentityField] ExactDecimal MeanReversionRate,
    [property: IdentityField] int SocLevels,
    [property: IdentityField] int ThroughputLevels,
    [property: IdentityField] BatteryDegradationPolicy Degradation)
{
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");
    public const int MinSocLevels = 5;
    public const int MaxSocLevels = 65;
    public const int MinThroughputLevels = 1;
    public const int MaxThroughputLevels = 17;

    public void Validate()
    {
        if (MeanReversionRate.CompareTo(default) < 0 || MeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Mean reversion rate must be between 0 and 50 per year.");
        if (SocLevels < MinSocLevels || SocLevels > MaxSocLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"State-of-charge grid levels must be an integer between {MinSocLevels} and {MaxSocLevels}.");
        if (ThroughputLevels < MinThroughputLevels || ThroughputLevels > MaxThroughputLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Throughput grid levels must be an integer between {MinThroughputLevels} and {MaxThroughputLevels}.");
        if (Degradation is null)
            throw new MarketDataException("battery_extrinsic_policy",
                "Select an explicit battery cycling degradation policy.");
        Degradation.Validate();
    }
}

/// <summary>
/// Explicit model parameters for the 2-factor short/long mean-reverting deterministic-seed
/// antithetic out-of-sample LSMC battery optimization model (D512 Increment 8 Slice 8D / D579).
/// </summary>
[EconomicDefinition("battery_2f_lsmc_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryTwoFactorLsmcParameters(
    [property: IdentityField] ExactDecimal ShortMeanReversionRate,
    [property: IdentityField] ExactDecimal LongMeanReversionRate,
    [property: IdentityField] ExactDecimal ShortFactorWeight,
    [property: IdentityField] ExactDecimal LongFactorWeight,
    [property: IdentityField] ExactDecimal ShortLongCorrelation,
    [property: IdentityField] int SocLevels,
    [property: IdentityField] int ThroughputLevels,
    [property: IdentityField] int PathCount,
    long Seed,
    [property: IdentityField] int BasisOrder,
    [property: IdentityField] BatteryDegradationPolicy Degradation)
{
    [IdentityField] public string SeedText => Seed.ToString(CultureInfo.InvariantCulture);

    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");
    public static readonly ExactDecimal MaxFactorWeight = ExactDecimal.Parse("10");
    public static readonly ExactDecimal One = ExactDecimal.Parse("1");
    public static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");
    public const int MinSocLevels = 5;
    public const int MaxSocLevels = 65;
    public const int MinThroughputLevels = 1;
    public const int MaxThroughputLevels = 17;
    public const int MinPaths = 64;
    public const int MaxPaths = 16_384;
    public const long MinSeed = -9_007_199_254_740_991L;
    public const long MaxSeed = 9_007_199_254_740_991L;

    public void Validate()
    {
        if (ShortMeanReversionRate.CompareTo(default) < 0 || ShortMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Short-factor mean reversion rate must be between 0 and 50 per year.");
        if (LongMeanReversionRate.CompareTo(default) < 0 || LongMeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Long-factor mean reversion rate must be between 0 and 50 per year.");
        if (ShortMeanReversionRate.CompareTo(LongMeanReversionRate) < 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Short-factor mean reversion rate must be greater than or equal to long-factor mean reversion rate.");
        if (ShortFactorWeight.CompareTo(default) < 0 || ShortFactorWeight.CompareTo(MaxFactorWeight) > 0 ||
            LongFactorWeight.CompareTo(default) < 0 || LongFactorWeight.CompareTo(MaxFactorWeight) > 0 ||
            (ShortFactorWeight.CompareTo(default) == 0 && LongFactorWeight.CompareTo(default) == 0))
            throw new MarketDataException("battery_extrinsic_policy",
                "Short and long factor weights must be nonnegative (up to 10) with at least one positive weight.");
        if (ShortLongCorrelation.CompareTo(MinusOne) < 0 || ShortLongCorrelation.CompareTo(One) > 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Short-long factor correlation must be between -1 and 1.");
        if (ShortMeanReversionRate.CompareTo(LongMeanReversionRate) == 0 &&
            ShortFactorWeight.CompareTo(LongFactorWeight) == 0 &&
            ShortLongCorrelation.CompareTo(MinusOne) == 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "2-factor LSMC factors cannot cancel identically (equal mean reversion rates, equal positive weights, and correlation -1 yield zero variance).");
        if (SocLevels < MinSocLevels || SocLevels > MaxSocLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"State-of-charge grid levels must be an integer between {MinSocLevels} and {MaxSocLevels}.");
        if (ThroughputLevels < MinThroughputLevels || ThroughputLevels > MaxThroughputLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Throughput grid levels must be an integer between {MinThroughputLevels} and {MaxThroughputLevels}.");
        if (PathCount < MinPaths || PathCount > MaxPaths || (PathCount & 1) != 0)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Path count must be an even integer between {MinPaths} and {MaxPaths} for exact antithetic pairing.");
        if (Seed < MinSeed || Seed > MaxSeed)
            throw new MarketDataException("battery_extrinsic_policy",
                "Deterministic RNG seed must be an exact safe integer within [-9007199254740991, 9007199254740991].");
        if (BasisOrder is not (1 or 2))
            throw new MarketDataException("battery_extrinsic_policy",
                "Regression basis order must be explicitly 1 (linear) or 2 (quadratic).");
        if (Degradation is null)
            throw new MarketDataException("battery_extrinsic_policy",
                "Select an explicit battery cycling degradation policy.");
        Degradation.Validate();
    }
}

/// <summary>
/// Explicit model parameters for the Rolling Intrinsic + Intraday/Inter-Period Spread Option
/// Basket battery optimization model (D512 Increment 8 Slice 8D / D579).
/// </summary>
[EconomicDefinition("battery_rolling_intrinsic_spread_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryRollingIntrinsicSpreadParameters(
    [property: IdentityField] int SocLevels,
    [property: IdentityField] int ThroughputLevels,
    [property: IdentityField] string SpreadOptionModel,
    [property: IdentityField] ExactDecimal CorrelationDecayRatePerHour,
    [property: IdentityField] string BasketPairingPolicy,
    [property: IdentityField] BatteryDegradationPolicy Degradation)
{
    public const string BachelierNormal = "bachelier_normal_v1";
    public const string KirkLognormal = "kirk_lognormal_v1";
    public const string IntradayGreedyEnvelope = "intraday_greedy_envelope_v1";

    public static readonly ExactDecimal MaxDecayPerHour = ExactDecimal.Parse("10");
    public const int MinSocLevels = 5;
    public const int MaxSocLevels = 65;
    public const int MinThroughputLevels = 1;
    public const int MaxThroughputLevels = 17;

    public void Validate()
    {
        if (SocLevels < MinSocLevels || SocLevels > MaxSocLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"State-of-charge grid levels must be an integer between {MinSocLevels} and {MaxSocLevels}.");
        if (ThroughputLevels < MinThroughputLevels || ThroughputLevels > MaxThroughputLevels)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Throughput grid levels must be an integer between {MinThroughputLevels} and {MaxThroughputLevels}.");
        if (SpreadOptionModel is not (BachelierNormal or KirkLognormal))
            throw new MarketDataException("battery_extrinsic_policy",
                "Select an explicit spread option model (bachelier_normal_v1 or kirk_lognormal_v1).");
        if (CorrelationDecayRatePerHour.CompareTo(default) < 0 || CorrelationDecayRatePerHour.CompareTo(MaxDecayPerHour) > 0)
            throw new MarketDataException("battery_extrinsic_policy",
                "Inter-interval correlation decay rate per hour must be between 0 and 10.");
        if (BasketPairingPolicy != IntradayGreedyEnvelope)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Select the supported spread basket pairing policy explicitly ({IntradayGreedyEnvelope}).");
        if (Degradation is null)
            throw new MarketDataException("battery_extrinsic_policy",
                "Select an explicit battery cycling degradation policy.");
        Degradation.Validate();
    }
}

/// <summary>
/// Explicit versioned stochastic valuation policy for a booked battery energy storage right
/// (D512 Increment 8 Slice 8D / D579). Zero silent defaults: callers must explicitly select
/// one of the three stochastic models and its complete parameter and degradation block.
/// </summary>
[EconomicDefinition("battery_extrinsic_policy_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatteryExtrinsicPolicy(
    [property: IdentityField] string Model,
    [property: IdentityField] string DayCount,
    [property: IdentityField] string NumericalPolicy,
    [property: IdentityField] BatteryOneFactorOuLatticeParameters? OneFactorOuLattice,
    [property: IdentityField] BatteryTwoFactorLsmcParameters? TwoFactorLsmc,
    [property: IdentityField] BatteryRollingIntrinsicSpreadParameters? RollingIntrinsicSpread)
{
    public const string SuppliedPlan = "battery_supplied_plan_v1";
    public const string OneFactorOuLatticeDp = "battery_1f_ou_lattice_dp_v1";
    public const string TwoFactorLsmcModel = "battery_2f_lsmc_v1";
    public const string RollingIntrinsicSpreadModel = "battery_rolling_intrinsic_spread_v1";

    public const string DayCountActual365 = OptionNumericalPolicies.ActualOver365FixedInstant;
    public const string OneFactorOuNumericalPolicy = "battery_1f_ou_lattice_dp_exact_v1";
    public const string TwoFactorLsmcNumericalPolicy = "battery_2f_lsmc_antithetic_v1";
    public const string RollingIntrinsicNumericalPolicy = "battery_rolling_intrinsic_spread_exact_v1";

    public static readonly ImmutableArray<string> SupportedExtrinsicModels =
        [OneFactorOuLatticeDp, TwoFactorLsmcModel, RollingIntrinsicSpreadModel];

    public static BatteryExtrinsicPolicy ForOneFactorOuLattice(BatteryOneFactorOuLatticeParameters parameters) =>
        new(OneFactorOuLatticeDp, DayCountActual365, OneFactorOuNumericalPolicy, parameters, null, null);

    public static BatteryExtrinsicPolicy ForTwoFactorLsmc(BatteryTwoFactorLsmcParameters parameters) =>
        new(TwoFactorLsmcModel, DayCountActual365, TwoFactorLsmcNumericalPolicy, null, parameters, null);

    public static BatteryExtrinsicPolicy ForRollingIntrinsicSpread(BatteryRollingIntrinsicSpreadParameters parameters) =>
        new(RollingIntrinsicSpreadModel, DayCountActual365, RollingIntrinsicNumericalPolicy, null, null, parameters);

    public int SocLevels => Model switch
    {
        OneFactorOuLatticeDp => OneFactorOuLattice!.SocLevels,
        TwoFactorLsmcModel => TwoFactorLsmc!.SocLevels,
        RollingIntrinsicSpreadModel => RollingIntrinsicSpread!.SocLevels,
        _ => throw new MarketDataException("battery_extrinsic_policy", "Select a supported stochastic battery valuation model explicitly.")
    };

    public int ThroughputLevels => Model switch
    {
        OneFactorOuLatticeDp => OneFactorOuLattice!.ThroughputLevels,
        TwoFactorLsmcModel => TwoFactorLsmc!.ThroughputLevels,
        RollingIntrinsicSpreadModel => RollingIntrinsicSpread!.ThroughputLevels,
        _ => throw new MarketDataException("battery_extrinsic_policy", "Select a supported stochastic battery valuation model explicitly.")
    };

    public BatteryDegradationPolicy Degradation => Model switch
    {
        OneFactorOuLatticeDp => OneFactorOuLattice!.Degradation,
        TwoFactorLsmcModel => TwoFactorLsmc!.Degradation,
        RollingIntrinsicSpreadModel => RollingIntrinsicSpread!.Degradation,
        _ => throw new MarketDataException("battery_extrinsic_policy", "Select a supported stochastic battery valuation model explicitly.")
    };

    public void Validate()
    {
        if (DayCount != DayCountActual365)
            throw new MarketDataException("battery_extrinsic_policy",
                $"Select the supported day-count convention explicitly ({DayCountActual365}).");
        switch (Model)
        {
            case OneFactorOuLatticeDp:
                if (NumericalPolicy != OneFactorOuNumericalPolicy || OneFactorOuLattice is null || TwoFactorLsmc is not null || RollingIntrinsicSpread is not null)
                    throw new MarketDataException("battery_extrinsic_policy",
                        "1-factor arithmetic OU lattice DP requires its exact numerical policy and only its own parameter block.");
                OneFactorOuLattice.Validate();
                break;
            case TwoFactorLsmcModel:
                if (NumericalPolicy != TwoFactorLsmcNumericalPolicy || TwoFactorLsmc is null || OneFactorOuLattice is not null || RollingIntrinsicSpread is not null)
                    throw new MarketDataException("battery_extrinsic_policy",
                        "2-factor antithetic LSMC requires its exact numerical policy and only its own parameter block.");
                TwoFactorLsmc.Validate();
                break;
            case RollingIntrinsicSpreadModel:
                if (NumericalPolicy != RollingIntrinsicNumericalPolicy || RollingIntrinsicSpread is null || OneFactorOuLattice is not null || TwoFactorLsmc is not null)
                    throw new MarketDataException("battery_extrinsic_policy",
                        "Rolling Intrinsic + Spread Basket requires its exact numerical policy and only its own parameter block.");
                RollingIntrinsicSpread.Validate();
                break;
            default:
                throw new MarketDataException("battery_extrinsic_policy",
                    "Select a supported stochastic battery valuation model explicitly.");
        }
    }
}

/// <summary>One monthly curve/surface volatility input bound to extrinsic battery valuation.</summary>
[EconomicDefinition("battery_vol_mark_v1")]
public sealed record BatteryMonthlyVolatilityMark(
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

/// <summary>One cross-curve monthly correlation mark required when charge and discharge curves differ.</summary>
[EconomicDefinition("battery_corr_mark_v1")]
public sealed record BatteryCrossCurveCorrelationMark(
    [property: IdentityField] CurveKey FirstCurve,
    [property: IdentityField] CurveKey SecondCurve,
    [property: IdentityField] DateOnly Month,
    string Correlation,
    [property: IdentityField] Guid MarkId)
{
    [IdentityField] public string NormalizedCorrelation => LatticeDecimal.Parse(Correlation).ToString();
}

/// <summary>Bound monthly volatility and optional dual-curve correlation marks for extrinsic battery valuation.</summary>
[EconomicDefinition("battery_extrinsic_marks_v1")]
public sealed record BatteryExtrinsicMarks(
    ImmutableArray<BatteryMonthlyVolatilityMark> Volatilities,
    ImmutableArray<BatteryCrossCurveCorrelationMark> Correlations,
    [property: IdentityField] string Convention)
{
    internal static int CompareCurveKeys(CurveKey a, CurveKey b)
    {
        var cmp = string.CompareOrdinal(a.Code, b.Code);
        if (cmp != 0) return cmp;
        cmp = a.Revision.CatalogId.CompareTo(b.Revision.CatalogId);
        return cmp != 0 ? cmp : a.Revision.RevisionId.CompareTo(b.Revision.RevisionId);
    }

    [IdentityField]
    public ImmutableArray<BatteryMonthlyVolatilityMark> OrderedVolatilities =>
        Volatilities.IsDefault
            ? []
            : [.. Volatilities.OrderBy(v => v.Curve.Code, StringComparer.Ordinal)
                .ThenBy(v => v.Curve.Revision.CatalogId)
                .ThenBy(v => v.Curve.Revision.RevisionId)
                .ThenBy(v => v.Month)];

    [IdentityField]
    public ImmutableArray<BatteryCrossCurveCorrelationMark> OrderedCorrelations =>
        Correlations.IsDefault
            ? []
            : [.. Correlations.OrderBy(c => c.FirstCurve.Code, StringComparer.Ordinal)
                .ThenBy(c => c.FirstCurve.Revision.CatalogId)
                .ThenBy(c => c.FirstCurve.Revision.RevisionId)
                .ThenBy(c => c.SecondCurve.Code, StringComparer.Ordinal)
                .ThenBy(c => c.SecondCurve.Revision.CatalogId)
                .ThenBy(c => c.SecondCurve.Revision.RevisionId)
                .ThenBy(c => c.Month)];

    public void Validate()
    {
        if (Convention != ExerciseMarks.HeldLogReturn)
            throw new MarketDataException("battery_extrinsic_marks",
                $"Unsupported battery volatility mark convention '{Convention}'. Expected '{ExerciseMarks.HeldLogReturn}'.");
        if (Volatilities.IsDefaultOrEmpty)
            throw new MarketDataException("battery_extrinsic_marks",
                "Extrinsic battery valuation requires explicit monthly volatility marks for every floating power curve.");
        var seenVol = new HashSet<(CurveKey, DateOnly)>();
        var seenVolIds = new HashSet<Guid>();
        foreach (var v in Volatilities)
        {
            if (v is null || v.Volatility is null || v.Month.Day != 1)
                throw new MarketDataException("battery_extrinsic_marks",
                    "Every battery volatility mark must specify a valid curve, first-of-month bucket and volatility input.");
            if (!seenVol.Add((v.Curve, v.Month)))
                throw new MarketDataException("battery_extrinsic_marks",
                    $"Duplicate battery volatility mark for curve '{v.Curve.Code}' month {v.Month:yyyy-MM}.");
            if (v.Volatility.Id == Guid.Empty || !seenVolIds.Add(v.Volatility.Id))
                throw new MarketDataException("battery_extrinsic_marks",
                    $"Battery volatility mark for '{v.Curve.Code}' month {v.Month:yyyy-MM} must carry a unique non-empty volatility identifier.");
            if (LatticeDecimal.Parse(v.Volatility.Ratio.Format(30, MidpointRounding.ToEven)).CompareTo(default) < 0)
                throw new MarketDataException("battery_extrinsic_marks",
                    $"Battery volatility mark for '{v.Curve.Code}' month {v.Month:yyyy-MM} must be nonnegative.");
        }
        var seenCorr = new HashSet<(CurveKey, CurveKey, DateOnly)>();
        if (!Correlations.IsDefault)
        {
            var minusOne = LatticeDecimal.From(ExactDecimal.Parse("-1"));
            var plusOne = LatticeDecimal.From(ExactDecimal.Parse("1"));
            foreach (var c in Correlations)
            {
                if (c is null || c.Month.Day != 1 || c.FirstCurve == c.SecondCurve ||
                    CompareCurveKeys(c.FirstCurve, c.SecondCurve) > 0 || c.MarkId == Guid.Empty)
                    throw new MarketDataException("battery_extrinsic_marks",
                        "Battery cross-curve correlation marks must use distinct canonically ordered curves, first-of-month dates and a valid mark identifier.");
                if (!seenCorr.Add((c.FirstCurve, c.SecondCurve, c.Month)))
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Duplicate battery correlation mark for '{c.FirstCurve.Code}'/'{c.SecondCurve.Code}' month {c.Month:yyyy-MM}.");
                var rho = LatticeDecimal.Parse(c.Correlation);
                if (rho.CompareTo(minusOne) < 0 || rho.CompareTo(plusOne) > 0)
                    throw new MarketDataException("battery_extrinsic_marks",
                        $"Battery cross-curve correlation for '{c.FirstCurve.Code}'/'{c.SecondCurve.Code}' month {c.Month:yyyy-MM} must lie in [-1, 1].");
            }
        }
    }
}

/// <summary>Per-interval pricing, availability and payment schedule for extrinsic battery valuation.</summary>
public sealed record BatteryExtrinsicIntervalSpec(
    DeliveryInterval Interval,
    ExactDecimal AvailableFraction,
    CurveRequest? DischargeCurve,
    ExactDecimal? FixedDischargePrice,
    CurveRequest? ChargeCurve,
    ExactDecimal? FixedChargePrice,
    DateTimeOffset DischargePaymentAt,
    ValueTimingKind DischargePaymentTiming,
    DateTimeOffset ChargePaymentAt,
    ValueTimingKind ChargePaymentTiming,
    DateTimeOffset ThroughputPaymentAt,
    ValueTimingKind ThroughputPaymentTiming)
{
    public bool HasFloatingDischarge => DischargeCurve is not null;
    public bool HasFloatingCharge => ChargeCurve is not null;
}

/// <summary>One fixed whole-horizon right fee attached to an extrinsic battery contract.</summary>
public sealed record BatteryFixedFeeItem(
    string Name,
    ExactDecimal Coefficient,
    ExactDecimal Amount,
    DateTimeOffset PaymentAt,
    ValueTimingKind Timing);

/// <summary>Expected stochastic operating profile on a single delivery interval.</summary>
public sealed record BatteryExpectedInterval(
    DeliveryInterval Interval,
    ExactDecimal AvailableFraction,
    ExactDecimal ExpectedChargeMw,
    ExactDecimal ExpectedDischargeMw,
    ExactDecimal ExpectedChargeMwh,
    ExactDecimal ExpectedDischargeMwh,
    ExactDecimal ExpectedOpeningSocMwh,
    ExactDecimal ExpectedClosingSocMwh,
    ExactDecimal ExpectedThroughputMwh,
    ExactDecimal ExpectedDegradationCost,
    ExactDecimal ForwardDischargePrice,
    ExactDecimal ForwardChargePrice,
    ExactDecimal DischargeVolatility,
    ExactDecimal ChargeVolatility,
    ExactDecimal ChargeDischargeCorrelation);

/// <summary>One spread option leg in the Rolling Intrinsic + Spread Option Basket decomposition.</summary>
public sealed record BatterySpreadBasketLeg(
    int ChargeIntervalIndex,
    DateTimeOffset ChargeStart,
    int DischargeIntervalIndex,
    DateTimeOffset DischargeStart,
    bool IsReverseCycle,
    ExactDecimal InternalEnergyMwh,
    ExactDecimal GridChargeMwh,
    ExactDecimal GridDischargeMwh,
    ExactDecimal ForwardDischargePrice,
    ExactDecimal ForwardChargePrice,
    ExactDecimal EffectiveStrike,
    ExactDecimal PairCorrelation,
    ExactDecimal YearsToExercise,
    ExactDecimal IntrinsicUnitValue,
    ExactDecimal OptionUnitValue,
    ExactDecimal ExtrinsicUnitValue,
    ExactDecimal ExtrinsicContribution);

/// <summary>Solver work counters returned for auditability and performance tracking.</summary>
public sealed record BatteryExtrinsicWork(
    int Intervals,
    int SocLevels,
    int ThroughputLevels,
    int PeakPhysicalStates,
    int TotalPhysicalStates,
    int LatticeEpochs,
    int LeadQuadratureNodes,
    int MaxMarketNodesPerEpoch,
    long TotalEvaluatedStates,
    int PathCount,
    int BasisOrder,
    int SpreadBasketLegs);

/// <summary>Complete extrinsic battery valuation breakdown (economic decomposition, profiles, spread basket and work).</summary>
public sealed record BatteryExtrinsicEvaluation(
    string Model,
    string DayCount,
    string NumericalPolicy,
    ExactMoney TotalPresentValue,
    ExactMoney IntrinsicPresentValue,
    ExactMoney ExtrinsicValue,
    ExactMoney SuppliedPlanPresentValue,
    ExactMoney AccessFeePresentValue,
    ExactMoney OperatingPresentValue,
    ExactMoney IntrinsicOperatingPresentValue,
    ExactMoney ExpectedDegradationCost,
    ExactMoney IntrinsicDegradationCost,
    ExactDecimal ExpectedTotalChargeMwh,
    ExactDecimal ExpectedTotalDischargeMwh,
    ExactDecimal ExpectedTotalThroughputMwh,
    ExactDecimal ExpectedFullCycleEquivalents,
    ExactDecimal ExpectedClosingSocMwh,
    ImmutableArray<BatteryExpectedInterval> ExpectedIntervals,
    ImmutableArray<BatterySpreadBasketLeg> SpreadBasket,
    BatteryExtrinsicWork Work);
