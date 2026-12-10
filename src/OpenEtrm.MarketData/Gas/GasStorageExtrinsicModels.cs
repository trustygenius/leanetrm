using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Commands;

namespace OpenEtrm.MarketData.Gas;

/// <summary>
/// Explicit model parameters for the 1-factor mean-reverting trinomial lattice DP
/// commercial gas storage model (D512 Increment 8 Slice 8B / D576).
/// </summary>
[EconomicDefinition("gas_storage_1f_trinomial_dp_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageOneFactorTrinomialParameters(
    [property: IdentityField] ExactDecimal InventoryStep,
    [property: IdentityField] ExactDecimal MeanReversionRate)
{
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");

    public void Validate()
    {
        if (InventoryStep.CompareTo(default) <= 0)
            throw new MarketDataException("gas_storage_step", "Supply a positive inventory step in the contract's quantity.");
        if (MeanReversionRate.CompareTo(default) < 0 || MeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Mean reversion rate must be between 0 and 50 per year.");
    }
}

/// <summary>
/// Explicit model parameters for the 2-factor Schwartz-Smith seeded deterministic LSMC
/// commercial gas storage model (D512 Increment 8 Slice 8B / D576).
/// </summary>
[EconomicDefinition("gas_storage_2f_lsmc_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageTwoFactorLsmcParameters(
    [property: IdentityField] ExactDecimal InventoryStep,
    [property: IdentityField] ExactDecimal MeanReversionRate,
    [property: IdentityField] ExactDecimal ShortFactorWeight,
    [property: IdentityField] ExactDecimal LongFactorWeight,
    [property: IdentityField] ExactDecimal ShortLongCorrelation,
    [property: IdentityField] int PathCount,
    long Seed,
    [property: IdentityField] int BasisOrder)
{
    [IdentityField] public string SeedText => Seed.ToString(CultureInfo.InvariantCulture);
    public const int MinPaths = 64;
    public const int MaxPaths = 16_384;
    public const long MinSeed = -9_007_199_254_740_991L;
    public const long MaxSeed = 9_007_199_254_740_991L;
    public static readonly ExactDecimal MaxMeanReversionRate = ExactDecimal.Parse("50");
    public static readonly ExactDecimal MaxFactorWeight = ExactDecimal.Parse("10");
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");

    public void Validate()
    {
        if (InventoryStep.CompareTo(default) <= 0)
            throw new MarketDataException("gas_storage_step", "Supply a positive inventory step in the contract's quantity.");
        if (MeanReversionRate.CompareTo(default) < 0 || MeanReversionRate.CompareTo(MaxMeanReversionRate) > 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Short-factor mean reversion rate must be between 0 and 50 per year.");
        if (ShortFactorWeight.CompareTo(default) < 0 || ShortFactorWeight.CompareTo(MaxFactorWeight) > 0 ||
            LongFactorWeight.CompareTo(default) < 0 || LongFactorWeight.CompareTo(MaxFactorWeight) > 0 ||
            (ShortFactorWeight + LongFactorWeight).CompareTo(default) <= 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Supply nonnegative short and long factor weights (at most 10) with a strictly positive sum.");
        if (ShortLongCorrelation.CompareTo(MinusOne) < 0 || ShortLongCorrelation.CompareTo(One) > 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Short/long factor correlation must lie in [-1, 1].");
        // Reject exact degenerate cancellation (w_S == w_L > 0, rho == -1, alpha == 0 gives Var = 0;
        // also reject rho == -1 when both weights are equal because short-horizon variance vanishes as T -> 0).
        if (ShortLongCorrelation == MinusOne && ShortFactorWeight == LongFactorWeight && ShortFactorWeight.CompareTo(default) > 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Equal short and long factor weights with -1 correlation produce a degenerate zero-variance composite factor.");
        if (PathCount < MinPaths || PathCount > MaxPaths || (PathCount & 1) != 0)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                $"Path count must be an even integer between {MinPaths} and {MaxPaths} for exact antithetic pairing.");
        if (Seed < MinSeed || Seed > MaxSeed)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Deterministic RNG seed must be an exact safe integer within [-9007199254740991, 9007199254740991].");
        if (BasisOrder is not (1 or 2))
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Regression basis order must be explicitly 1 (linear) or 2 (quadratic).");
    }
}

/// <summary>One explicit inter-month correlation pair (FirstMonth &lt; SecondMonth) for the CSO basket model.</summary>
[EconomicDefinition("gas_storage_month_pair_corr_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageMonthPairCorrelation(
    [property: IdentityField] DateOnly FirstMonth,
    [property: IdentityField] DateOnly SecondMonth,
    [property: IdentityField] ExactDecimal Correlation)
{
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");

    public void Validate()
    {
        if (FirstMonth.Day != 1 || SecondMonth.Day != 1 || FirstMonth >= SecondMonth)
            throw new MarketDataException("gas_storage_extrinsic_correlation",
                "Each explicit inter-month correlation pair must name two ordered first-of-month dates (firstMonth < secondMonth).");
        if (Correlation.CompareTo(MinusOne) < 0 || Correlation.CompareTo(One) > 0)
            throw new MarketDataException("gas_storage_extrinsic_correlation",
                "Each inter-month correlation must lie in [-1, 1].");
    }
}

/// <summary>
/// Explicit model parameters for the Rolling Intrinsic + Calendar Spread Option basket
/// commercial gas storage model (D512 Increment 8 Slice 8B / D576).
/// </summary>
[EconomicDefinition("gas_storage_rolling_intrinsic_cso_params_v1")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GasStorageRollingIntrinsicCsoParameters(
    [property: IdentityField] ExactDecimal InventoryStep,
    [property: IdentityField] string SpreadOptionModel,
    [property: IdentityField] string CorrelationPolicy,
    [property: IdentityField] ExactDecimal? CorrelationDecayRate,
    ImmutableArray<GasStorageMonthPairCorrelation>? PairCorrelations,
    [property: IdentityField] string BasketPairingPolicy)
{
    public static readonly ExactDecimal MaxCorrelationDecayRate = ExactDecimal.Parse("50");

    [IdentityField]
    public ImmutableArray<GasStorageMonthPairCorrelation>? OrderedPairCorrelations =>
        PairCorrelations is { IsDefault: false } pairs
            ? [.. pairs.OrderBy(p => p.FirstMonth).ThenBy(p => p.SecondMonth)]
            : null;

    public void Validate()
    {
        if (InventoryStep.CompareTo(default) <= 0)
            throw new MarketDataException("gas_storage_step", "Supply a positive inventory step in the contract's quantity.");
        if (SpreadOptionModel is not (GasStorageExtrinsicPolicy.SpreadOptionKirk or GasStorageExtrinsicPolicy.SpreadOptionBachelier))
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Select a supported calendar spread option pricing model explicitly (kirk_lognormal_v1 or bachelier_normal_v1).");
        if (BasketPairingPolicy != GasStorageExtrinsicPolicy.BasketMonthlyGreedyCapacity)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Select the supported CSO basket capacity pairing policy explicitly (monthly_greedy_capacity_v1).");
        if (CorrelationPolicy == GasStorageExtrinsicPolicy.CorrelationExponentialDecay)
        {
            if (CorrelationDecayRate is not { } beta || beta.CompareTo(default) < 0 || beta.CompareTo(MaxCorrelationDecayRate) > 0)
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Exponential decay correlation requires an explicit decay rate in [0, 50] per year.");
            if (PairCorrelations is not null)
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Do not supply explicit pair correlations when using exponential_decay_v1; pass null.");
        }
        else if (CorrelationPolicy == GasStorageExtrinsicPolicy.CorrelationExplicitMatrix)
        {
            if (CorrelationDecayRate is not null)
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Do not supply correlationDecayRate when using explicit_matrix_v1.");
            if (PairCorrelations is null || PairCorrelations.Value.IsDefault)
                throw new MarketDataException("gas_storage_extrinsic_correlation",
                    "Explicit matrix correlation requires the complete pairCorrelations list (may be empty only for single-month contracts).");
            var seen = new HashSet<(DateOnly, DateOnly)>();
            foreach (var pair in PairCorrelations.Value)
            {
                if (pair is null)
                    throw new MarketDataException("gas_storage_extrinsic_correlation", "Correlation pair entries cannot be null.");
                pair.Validate();
                if (!seen.Add((pair.FirstMonth, pair.SecondMonth)))
                    throw new MarketDataException("gas_storage_extrinsic_correlation",
                        $"Duplicate inter-month correlation pair ({pair.FirstMonth:yyyy-MM}, {pair.SecondMonth:yyyy-MM}).");
            }
        }
        else
        {
            throw new MarketDataException("gas_storage_extrinsic_policy",
                "Select a supported inter-month correlation policy explicitly (exponential_decay_v1 or explicit_matrix_v1).");
        }
    }
}

/// <summary>
/// Explicit versioned stochastic valuation policy for a commercial gas storage contract (D512 Increment 8 Slice 8B / D576).
/// Zero silent defaults: the caller must select one of the three supported stochastic model versions and its complete parameter block.
/// </summary>
[EconomicDefinition("gas_storage_extrinsic_policy_v1")]
public sealed record GasStorageExtrinsicPolicy(
    [property: IdentityField] string Model,
    [property: IdentityField] string DayCount,
    [property: IdentityField] string NumericalPolicy,
    [property: IdentityField] GasStorageOneFactorTrinomialParameters? OneFactorTrinomial,
    [property: IdentityField] GasStorageTwoFactorLsmcParameters? TwoFactorLsmc,
    [property: IdentityField] GasStorageRollingIntrinsicCsoParameters? RollingIntrinsicCso)
{
    public const string PlanValuation = "gas_storage_plan_v1";
    public const string OneFactorTrinomialDp = "gas_storage_1f_trinomial_dp_v1";
    public const string TwoFactorLsmcModel = "gas_storage_2f_lsmc_v1";
    public const string RollingIntrinsicCsoModel = "gas_storage_rolling_intrinsic_cso_v1";

    public const string DayCountActual365 = OptionNumericalPolicies.ActualOver365FixedInstant;
    public const string OneFactorNumericalPolicy = "gas_storage_1f_trinomial_dp_exact_v1";
    public const string TwoFactorNumericalPolicy = "gas_storage_2f_lsmc_antithetic_v1";
    public const string CsoNumericalPolicy = "gas_storage_cso_lattice_decimal_v1";

    public const string SpreadOptionKirk = "kirk_lognormal_v1";
    public const string SpreadOptionBachelier = "bachelier_normal_v1";
    public const string CorrelationExponentialDecay = "exponential_decay_v1";
    public const string CorrelationExplicitMatrix = "explicit_matrix_v1";
    public const string BasketMonthlyGreedyCapacity = "monthly_greedy_capacity_v1";

    public static readonly ImmutableArray<string> SupportedExtrinsicModels =
        [OneFactorTrinomialDp, TwoFactorLsmcModel, RollingIntrinsicCsoModel];

    public static GasStorageExtrinsicPolicy ForOneFactorTrinomial(GasStorageOneFactorTrinomialParameters parameters) =>
        new(OneFactorTrinomialDp, DayCountActual365, OneFactorNumericalPolicy, parameters, null, null);

    public static GasStorageExtrinsicPolicy ForTwoFactorLsmc(GasStorageTwoFactorLsmcParameters parameters) =>
        new(TwoFactorLsmcModel, DayCountActual365, TwoFactorNumericalPolicy, null, parameters, null);

    public static GasStorageExtrinsicPolicy ForRollingIntrinsicCso(GasStorageRollingIntrinsicCsoParameters parameters) =>
        new(RollingIntrinsicCsoModel, DayCountActual365, CsoNumericalPolicy, null, null, parameters);

    public ExactDecimal InventoryStep => Model switch
    {
        OneFactorTrinomialDp => OneFactorTrinomial!.InventoryStep,
        TwoFactorLsmcModel => TwoFactorLsmc!.InventoryStep,
        RollingIntrinsicCsoModel => RollingIntrinsicCso!.InventoryStep,
        _ => throw new MarketDataException("gas_storage_extrinsic_policy", "Select a supported stochastic gas storage model explicitly.")
    };

    public void Validate()
    {
        if (DayCount != DayCountActual365)
            throw new MarketDataException("gas_storage_extrinsic_policy",
                $"Select the supported day-count convention explicitly ({DayCountActual365}).");
        switch (Model)
        {
            case OneFactorTrinomialDp:
                if (NumericalPolicy != OneFactorNumericalPolicy || OneFactorTrinomial is null || TwoFactorLsmc is not null || RollingIntrinsicCso is not null)
                    throw new MarketDataException("gas_storage_extrinsic_policy",
                        "1-factor trinomial DP requires its exact numerical policy and only its own parameter block.");
                OneFactorTrinomial.Validate();
                break;
            case TwoFactorLsmcModel:
                if (NumericalPolicy != TwoFactorNumericalPolicy || TwoFactorLsmc is null || OneFactorTrinomial is not null || RollingIntrinsicCso is not null)
                    throw new MarketDataException("gas_storage_extrinsic_policy",
                        "2-factor LSMC requires its exact numerical policy and only its own parameter block.");
                TwoFactorLsmc.Validate();
                break;
            case RollingIntrinsicCsoModel:
                if (NumericalPolicy != CsoNumericalPolicy || RollingIntrinsicCso is null || OneFactorTrinomial is not null || TwoFactorLsmc is not null)
                    throw new MarketDataException("gas_storage_extrinsic_policy",
                        "Rolling intrinsic + CSO requires its exact numerical policy and only its own parameter block.");
                RollingIntrinsicCso.Validate();
                break;
            default:
                throw new MarketDataException("gas_storage_extrinsic_policy",
                    "Select a supported stochastic gas storage valuation model explicitly.");
        }
    }
}

/// <summary>One monthly volatility input (from direct curve marks or an ATM k=0 bound listed surface) for gas storage extrinsic valuation.</summary>
[EconomicDefinition("gas_storage_vol_mark_v1")]
public sealed record GasStorageMonthlyVolatilityMark(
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

/// <summary>One cross-curve monthly correlation mark (required only when InjectionCurve != WithdrawalCurve).</summary>
[EconomicDefinition("gas_storage_corr_mark_v1")]
public sealed record GasStorageCrossCurveCorrelationMark(
    [property: IdentityField] CurveKey FirstCurve,
    [property: IdentityField] CurveKey SecondCurve,
    [property: IdentityField] DateOnly Month,
    string Correlation,
    [property: IdentityField] Guid MarkId)
{
    [IdentityField] public string NormalizedCorrelation => LatticeDecimal.Parse(Correlation).ToString();
}

/// <summary>Bound volatility and optional cross-curve correlation marks for extrinsic gas storage valuation.</summary>
[EconomicDefinition("gas_storage_extrinsic_marks_v1")]
public sealed record GasStorageExtrinsicMarks(
    ImmutableArray<GasStorageMonthlyVolatilityMark> Volatilities,
    ImmutableArray<GasStorageCrossCurveCorrelationMark> CrossCurveCorrelations,
    [property: IdentityField] string Convention)
{
    [IdentityField]
    public ImmutableArray<GasStorageMonthlyVolatilityMark> OrderedVolatilities =>
        Volatilities.IsDefault
            ? []
            : [.. Volatilities
                .OrderBy(v => DefinitionIdentity.CanonicalTerm(v.Curve), StringComparer.Ordinal)
                .ThenBy(v => v.Month)];

    [IdentityField]
    public ImmutableArray<GasStorageCrossCurveCorrelationMark> OrderedCorrelations =>
        CrossCurveCorrelations.IsDefault
            ? []
            : [.. CrossCurveCorrelations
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
        ImmutableDictionary<(CurveKey First, CurveKey Second, DateOnly Month), LatticeDecimal> CrossCorrs)
        Require(ImmutableArray<GasStorageContractDay> days)
    {
        static bool ValidCurve(CurveKey c) =>
            c.Revision.CatalogId != Guid.Empty && c.Revision.RevisionId != Guid.Empty && !string.IsNullOrWhiteSpace(c.Code);

        if (Convention != ExerciseMarks.HeldLogReturn || Volatilities.IsDefaultOrEmpty || CrossCurveCorrelations.IsDefault)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Extrinsic storage valuation requires monthly curve volatility marks under curve_marks_log_return_held_v1.");

        var vols = ImmutableDictionary.CreateBuilder<(CurveKey, DateOnly), VolatilityInput>();
        var seenVolIds = new HashSet<Guid>();
        foreach (var item in Volatilities)
        {
            if (item is null || !ValidCurve(item.Curve) || item.Volatility is null || item.Volatility.Id == Guid.Empty || item.Month.Day != 1)
                throw new MarketDataException("gas_storage_extrinsic_marks", "Supply valid first-of-month volatility inputs.");
            if (item.Volatility.BucketMonth is { } bm && bm != item.Month)
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Volatility bucket month ({bm:yyyy-MM}) does not match delivery month ({item.Month:yyyy-MM}) for '{item.Curve.Code}'.");
            if (!seenVolIds.Add(item.Volatility.Id))
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Duplicate volatility input identifier for curve '{item.Curve.Code}' in {item.Month:yyyy-MM}.");
            if (!vols.TryAdd((item.Curve, item.Month), item.Volatility))
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Duplicate volatility mark for curve '{item.Curve.Code}' in {item.Month:yyyy-MM}.");
        }

        var requiredPairs = new HashSet<(CurveKey Curve, DateOnly Month)>();
        var requiredCross = new HashSet<(CurveKey First, CurveKey Second, DateOnly Month)>();
        foreach (var day in days)
        {
            var month = new DateOnly(day.GasDay.OperatingDate.Year, day.GasDay.OperatingDate.Month, 1);
            requiredPairs.Add((day.Injection.Curve, month));
            requiredPairs.Add((day.Withdrawal.Curve, month));
            if (day.Injection.Curve != day.Withdrawal.Curve)
            {
                var (first, second) = CanonicalPair(day.Injection.Curve, day.Withdrawal.Curve);
                requiredCross.Add((first, second, month));
            }
        }

        foreach (var req in requiredPairs)
        {
            if (!vols.ContainsKey(req))
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Missing curve volatility mark for '{req.Curve.Code}' in {req.Month:yyyy-MM}.");
        }
        if (vols.Count != requiredPairs.Count)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Extrinsic storage volatility marks must match the contract's exact required curve and delivery-month set with no unused marks.");

        var one = LatticeDecimal.Parse("1");
        var minusOne = LatticeDecimal.Parse("-1");
        var corrs = ImmutableDictionary.CreateBuilder<(CurveKey, CurveKey, DateOnly), LatticeDecimal>();
        foreach (var c in CrossCurveCorrelations)
        {
            if (c is null || c.MarkId == Guid.Empty || !ValidCurve(c.FirstCurve) || !ValidCurve(c.SecondCurve) ||
                c.Month.Day != 1 || CompareCurves(c.FirstCurve, c.SecondCurve) >= 0)
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    "Cross-curve correlation marks must use ordered distinct curves, valid mark identifiers, and first-of-month dates.");
            LatticeDecimal parsed;
            try { parsed = LatticeDecimal.Parse(c.Correlation); }
            catch (MarketDataException)
            {
                throw new MarketDataException("gas_storage_extrinsic_marks", "Supply exact decimal cross-curve correlations in [-1, 1].");
            }
            if (parsed.CompareTo(minusOne) < 0 || parsed.CompareTo(one) > 0)
                throw new MarketDataException("gas_storage_extrinsic_marks", "Cross-curve correlation must lie in [-1, 1].");
            if (!corrs.TryAdd((c.FirstCurve, c.SecondCurve, c.Month), parsed))
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Duplicate cross-curve correlation mark for ({c.FirstCurve.Code}, {c.SecondCurve.Code}) in {c.Month:yyyy-MM}.");
        }

        foreach (var req in requiredCross)
        {
            if (!corrs.ContainsKey(req))
                throw new MarketDataException("gas_storage_extrinsic_marks",
                    $"Missing cross-curve correlation mark for ({req.First.Code}, {req.Second.Code}) in {req.Month:yyyy-MM}.");
        }
        if (corrs.Count != requiredCross.Count)
            throw new MarketDataException("gas_storage_extrinsic_marks",
                "Cross-curve correlation marks must match the contract's exact required cross-curve pairs with no unused marks.");

        return (vols.ToImmutable(), corrs.ToImmutable());
    }
}

/// <summary>Expected daily storage inventory and flow profile under the selected stochastic model.</summary>
public sealed record GasStorageExpectedDay(
    DateOnly GasDay,
    ExactDecimal ExpectedOpeningInventory,
    ExactDecimal ExpectedClosingInventory,
    ExactDecimal ExpectedInjection,
    ExactDecimal ExpectedWithdrawal,
    ExactDecimal ForwardInjectionPrice,
    ExactDecimal ForwardWithdrawalPrice,
    ExactDecimal InjectionVolatility,
    ExactDecimal WithdrawalVolatility);

/// <summary>One allocated monthly calendar spread option leg in the Rolling Intrinsic + CSO basket.</summary>
public sealed record GasStorageCsoBasketLeg(
    DateOnly InjectionMonth,
    DateOnly WithdrawalMonth,
    ExactDecimal AllocatedQuantity,
    ExactDecimal InjectionForward,
    ExactDecimal WithdrawalForward,
    ExactDecimal InjectionVolatility,
    ExactDecimal WithdrawalVolatility,
    ExactDecimal Correlation,
    ExactDecimal YearsToExpiry,
    ExactDecimal OptionUnitValue,
    ExactDecimal IntrinsicUnitValue,
    ExactDecimal TimeUnitValue,
    ExactDecimal ExtrinsicContribution);

/// <summary>Deterministic work counters emitted alongside every extrinsic gas storage valuation.</summary>
public sealed record GasStorageExtrinsicWork(
    int GasDays,
    int InventoryLevels,
    int PriceSteps,
    int MaximumPriceNodes,
    long DecisionStates,
    int Paths,
    int CsoPairsEvaluated,
    int CsoPairsAllocated);

/// <summary>Complete valuation breakdown for an extrinsic commercial gas storage evaluation.</summary>
public sealed record GasStorageExtrinsicValuationDetail(
    string Model,
    ExactMoney TotalPresentValue,
    ExactMoney IntrinsicPresentValue,
    ExactMoney ExtrinsicValue,
    ExactMoney CapacityChargePresentValue,
    ExactMoney OperatingPresentValue,
    ExactMoney IntrinsicOperatingPresentValue,
    ImmutableArray<GasStorageExpectedDay> ExpectedDays,
    ImmutableArray<GasStorageCsoBasketLeg> CsoBasket,
    GasStorageExtrinsicWork Work);
