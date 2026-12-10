using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Options;

/// <summary>Exact published volatility surface definition version that owns dated volatility shock defaults (D512).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceShockOwner(Guid CatalogId, Guid DefinitionId, int Version)
{
    public void RequireValid()
    {
        if (CatalogId == Guid.Empty || DefinitionId == Guid.Empty || Version is < 1 or > VolSurfaceDefinitions.MaxVersion)
            throw new MarketDataException("vol_surface_shock_owner", "Name an exact published volatility surface definition version.");
    }
}

/// <summary>A surface definition's default volatility shock: either an exact positive absolute annualized volatility amount
/// below 1.0 (100 volatility points) or an exact positive relative fraction below 0.5 (50% of volatility, so double-down
/// central differences remain strictly positive), each admitting an exact half step.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceShockDefault(string Basis, string? Amount)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public OpenEtrm.MarketData.Risk.RelativeRiskStability? Stability{get;init;}
    public const string Absolute = "absolute";
    public const string Relative = "relative";
    public const string VolatilityPoints = "volatility_points";
    public static readonly ImmutableArray<string> SupportedBases = [Absolute, Relative];
    public static readonly ImmutableArray<string> AuthoringBases = [VolatilityPoints, Absolute, Relative];
    private static readonly ExactDecimal Two = ExactDecimal.Parse("2");
    private static readonly ExactDecimal AbsoluteBound = ExactDecimal.Parse("1");
    private static readonly ExactDecimal RelativeBound = ExactDecimal.Parse("0.5");

    public VolSurfaceShockDefault Normalize()
    {
        if (Basis is not (Absolute or Relative or VolatilityPoints) || Amount is null)
            throw Invalid("State an absolute or relative annualized volatility shock default (for example 0.01 for one volatility point or 0.05 for 5% relative).");
        try
        {
            var amount=Number(Amount);var basis=Basis;
            if(basis==VolatilityPoints){amount=amount.DivideExact(ExactDecimal.Parse("100"));basis=Absolute;}
            RequireSize(basis,amount);
            return this with{Basis=basis,Amount=amount.ToString(),Stability=Stability?.Normalize()};
        }
        catch(MarketDataException error){throw new MarketDataException("vol_surface_shock_default",error.Message,error);}
    }

    public ExactDecimal Size() => ExactDecimal.Parse(Normalize().Amount!);

    private static ExactDecimal Number(string text)
    {
        try { return ExactDecimal.Parse(text); }
        catch (MarketDataException error)
        {
            throw new MarketDataException("vol_surface_shock_default", "State the amount as a plain decimal with at most 18 fractional digits.", error);
        }
    }

    private static void RequireSize(string basis, ExactDecimal size)
    {
        if (size.CompareTo(default) <= 0) throw Invalid("A volatility default shock must be positive.");
        if (basis == Absolute && size.CompareTo(AbsoluteBound) >= 0)
            throw Invalid("An absolute volatility default shock must be below 1 (100 volatility points).");
        if (basis == Relative && size.CompareTo(RelativeBound) >= 0)
            throw Invalid("A relative volatility default shock must be below 0.5 (50% of volatility) so double-down shifts stay positive.");
        try { _ = size.DivideExact(Two); }
        catch (MarketDataException error)
        {
            throw new MarketDataException("vol_surface_shock_default", "A volatility default shock must have an exact half step.", error);
        }
    }

    private static MarketDataException Invalid(string message) => new("vol_surface_shock_default", message);
}

/// <summary>Supported model-transport wing rules for sticky-moneyness smile transport (D512 Increment 3 / D522).</summary>
public static class VolTransportWingRules
{
    public const string ModelContinuation = "model_continuation_v1";
    public const string Refuse = "refuse";
    public static readonly ImmutableArray<string> Supported = [ModelContinuation, Refuse];

    public static string? ValidateOptional(string? wingRule)
    {
        if (wingRule is null) return null;
        if (wingRule is ModelContinuation or Refuse) return wingRule;
        throw new MarketDataException("vol_surface_definition",
            $"Unsupported transport wing rule '{wingRule}'; choose '{ModelContinuation}' or '{Refuse}'.");
    }
}

/// <summary>Explicit option volatility dynamics choices for surface-backed risk and P&amp;L attribution (D512 Increment 3 / D522).</summary>
public static class VolSurfaceDynamics
{
    public const string StickyStrike = "sticky_strike_v1";
    public const string StickyMoneynessModel = "sticky_moneyness_model_v1";
    public static readonly ImmutableArray<string> Supported = [StickyStrike, StickyMoneynessModel];

    public const string StickyStrikeDelta = "sticky_strike_delta";
    public const string StickyStrikeGamma = "sticky_strike_gamma";
    public const string StickyStrikeMixedGamma = "sticky_strike_mixed_gamma";
    public const string FixedStrikeVega = "fixed_strike_vega";
    public const string StickyMoneynessDelta = "sticky_moneyness_delta";
    public const string StickyMoneynessGamma = "sticky_moneyness_gamma";
    public const string StickyMoneynessMixedGamma = "sticky_moneyness_mixed_gamma";
    public const string FixedMoneynessVega = "fixed_moneyness_vega";

    public static string? ValidateOptional(string? dynamics)
    {
        if (dynamics is null) return null;
        if (dynamics is StickyStrike or StickyMoneynessModel) return dynamics;
        throw new MarketDataException("vol_dynamics",
            $"Unsupported option volatility dynamics '{dynamics}'; choose '{StickyStrike}' or '{StickyMoneynessModel}'.");
    }

    public static string Require(string? dynamics) =>
        ValidateOptional(dynamics) ?? throw new MarketDataException("vol_dynamics",
            $"Choose explicit option volatility dynamics ('{StickyStrike}' or '{StickyMoneynessModel}').");

    // A measure is named after the dynamics it was taken under, which must be stated and supported.
    public static string DeltaMeasure(string? dynamics) =>
        Require(dynamics) == StickyMoneynessModel ? StickyMoneynessDelta : StickyStrikeDelta;

    public static string GammaMeasure(string? dynamics) =>
        Require(dynamics) == StickyMoneynessModel ? StickyMoneynessGamma : StickyStrikeGamma;

    public static string MixedGammaMeasure(string? dynamics) =>
        Require(dynamics) == StickyMoneynessModel ? StickyMoneynessMixedGamma : StickyStrikeMixedGamma;

    public static string VegaMeasure(string? dynamics) =>
        Require(dynamics) == StickyMoneynessModel ? FixedMoneynessVega : FixedStrikeVega;
}

/// <summary>Supported off-anchor strike interpolation policies on a volatility surface definition (D512 Increment 7 / D575).</summary>
public static class VolStrikeInterpolationPolicies
{
    public const string None = "none";
    public const string TotalVarianceLinear = "total_variance_linear_v1";
    public const string ResidualCubicSpline = "residual_cubic_spline_v1";
    public static readonly ImmutableArray<string> Supported = [None, TotalVarianceLinear, ResidualCubicSpline];

    public static string? ValidateOptional(string? policy)
    {
        if (policy is null) return null;
        if (policy is None or TotalVarianceLinear or ResidualCubicSpline) return policy;
        throw new MarketDataException("vol_surface_definition",
            "Unsupported strike interpolation policy; choose listed anchors only, linear total variance, or residual cubic spline.");
    }

    public static bool InterpolatesOffAnchor(string? policy) => policy is TotalVarianceLinear or ResidualCubicSpline;
}

/// <summary>Supported off-anchor strike extrapolation policies when strike interpolation is enabled (D512 Increment 7 / D575).</summary>
public static class VolStrikeExtrapolationPolicies
{
    public const string Refuse = "refuse";
    public const string FlatVariance = "flat_variance_v1";
    public const string ModelContinuation = "model_continuation_v1";
    public static readonly ImmutableArray<string> Supported = [Refuse, FlatVariance, ModelContinuation];

    public static string? ValidateOptional(string? policy)
    {
        if (policy is null) return null;
        if (policy is Refuse or FlatVariance or ModelContinuation) return policy;
        throw new MarketDataException("vol_surface_definition",
            "Unsupported strike extrapolation policy; choose refuse out-of-range strikes, flat total variance, or smooth model continuation.");
    }
}

/// <summary>Supported same-underlying time interpolation policies on a volatility surface definition (D512 Increment 7 / D575).</summary>
public static class VolTimeInterpolationPolicies
{
    public const string None = "none";
    public const string TotalVarianceLinear = "total_variance_linear_v1";
    public static readonly ImmutableArray<string> Supported = [None, TotalVarianceLinear];

    public static string? ValidateOptional(string? policy)
    {
        if (policy is null) return null;
        if (policy is None or TotalVarianceLinear) return policy;
        throw new MarketDataException("vol_surface_definition",
            "Unsupported time interpolation policy; choose listed expiries only or same-underlying linear total variance.");
    }

    public static bool InterpolatesOffAnchor(string? policy) => policy == TotalVarianceLinear;
}

/// <summary>Cross-field validation for Increment 7 off-anchor coordinate policies and the D512 arbitrage=refuse guardrail.</summary>
public static class VolCoordinatePolicies
{
    public static (string? StrikeInterpolation, string? StrikeExtrapolation, string? TimeInterpolation) Validate(
        string? arbitragePolicy,
        string? strikeInterpolation,
        string? strikeExtrapolation,
        string? timeInterpolation)
    {
        var strike = VolStrikeInterpolationPolicies.ValidateOptional(strikeInterpolation);
        var extrap = VolStrikeExtrapolationPolicies.ValidateOptional(strikeExtrapolation);
        var time = VolTimeInterpolationPolicies.ValidateOptional(timeInterpolation);

        if (VolStrikeInterpolationPolicies.InterpolatesOffAnchor(strike))
        {
            if (extrap is null)
                throw new MarketDataException("vol_strike_extrapolation_required",
                    "Off-anchor strike interpolation requires an explicit strike extrapolation policy (refuse out-of-range strikes, flat total variance, or smooth model continuation).");
        }
        else if (extrap is not null)
        {
            throw new MarketDataException("vol_surface_definition",
                "Strike extrapolation may only be configured when off-anchor strike interpolation is enabled.");
        }

        if (VolTimeInterpolationPolicies.InterpolatesOffAnchor(time) && strike is null)
        {
            throw new MarketDataException("vol_surface_definition",
                "Same-underlying time interpolation requires an explicit strike interpolation policy (listed anchors only, linear total variance, or residual cubic spline).");
        }

        if (VolStrikeInterpolationPolicies.InterpolatesOffAnchor(strike) || VolTimeInterpolationPolicies.InterpolatesOffAnchor(time))
        {
            if (arbitragePolicy is null)
                throw new MarketDataException("vol_arbitrage_policy_required",
                    "Off-anchor strike or time interpolation requires the static-arbitrage policy to refuse violations.");
            if (arbitragePolicy != VolArbitragePolicies.Refuse)
                throw new MarketDataException("vol_surface_definition",
                    "Off-anchor strike or time interpolation requires the static-arbitrage policy to refuse violations rather than only report them.");
        }

        return (strike, extrap, time);
    }
}

/// <summary>Draft terms of a versioned volatility surface definition (D512, Increment 1; wing rule Increment 3; arbitrage policy Increment 6; OTC coordinate policies Increment 7).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceDefinitionDraft(string? Code, string? Name, string? ProductCode, string? ModelId, string? SolverPolicy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TransportWingRule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArbitragePolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StrikeInterpolationPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StrikeExtrapolationPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TimeInterpolationPolicy = null);

/// <summary>Exact published surface definition reference retained on a fitted surface revision.</summary>
public sealed record SurfaceDefinitionRef(Guid Id, int Version, string Code, string Name, string? TransportWingRule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArbitragePolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StrikeInterpolationPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StrikeExtrapolationPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TimeInterpolationPolicy = null);

/// <summary>Exact dated shock-default revision retained on a fitted surface revision.</summary>
public sealed record SurfaceShockDefaultRef(Guid RevisionId, int Revision, string Basis, ExactDecimal Amount);

/// <summary>Exact certified binding, published surface definition version and stored surface revision behind a surface-backed valuation (D512 Increment 2).</summary>
public sealed record VolSurfaceAnchorRef(Guid BindingId, Guid DefinitionId, int DefinitionVersion, Guid SurfaceRevisionId);

/// <summary>A pinned stored volatility surface resolved through a product's certified binding for surface-backed option valuation.</summary>
public sealed record BoundVolSurface(
    VolSurfaceAnchorRef Source,
    string ProductCode,
    string ModelId,
    string SolverPolicy,
    DateTimeOffset ValuationAt,
    VolSurfaceResult Result,
    System.Collections.Immutable.ImmutableHashSet<Guid> InputObservationIds,
    bool InputsRevised)
{
    /// <summary>Optional explicit model-transport wing rule from the published surface definition (D512 Increment 3). Null on pre-0473 definitions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TransportWingRule { get; init; }

    /// <summary>Optional explicit static-arbitrage check policy from the published surface definition (D512 Increment 6). Null on pre-0525 quadratic definitions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ArbitragePolicy { get; init; }

    /// <summary>Optional explicit off-anchor strike interpolation policy from the published surface definition (D512 Increment 7). Null on pre-0539 definitions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StrikeInterpolationPolicy { get; init; }

    /// <summary>Optional explicit off-anchor strike extrapolation policy from the published surface definition (D512 Increment 7). Null on pre-0539 definitions or strike=none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StrikeExtrapolationPolicy { get; init; }

    /// <summary>Optional explicit same-underlying time interpolation policy from the published surface definition (D512 Increment 7). Null on pre-0539 definitions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimeInterpolationPolicy { get; init; }
}

public static partial class VolSurfaceDefinitions
{
    public const int MaxDefinitions = 64;
    public const int MaxVersion = 64;

    /// <summary>Deterministic parallel-surface target identity for a listed option product when no stored surface revision is bound (such as during surface fitting).</summary>
    public static Guid ProductTargetId(ReferenceKey product) =>
        ContractIdentity.FromCanonical($"vol_surface_product_target_v1:{product.Revision.CatalogId:D}:{product.Revision.RevisionId:D}:{product.Code}");

    [GeneratedRegex("^[a-z][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    /// <summary>The option numerical policy required for fitting a surface of a product with this exercise style.</summary>
    public static string SolverPolicyFor(string? exerciseStyle) => exerciseStyle switch
    {
        FuturesOptionTerms.American => OptionNumericalPolicies.CoxRossRubinstein,
        FuturesOptionTerms.European => OptionNumericalPolicies.Black76,
        _ => throw new MarketDataException("option_terms", $"Unsupported exercise style '{exerciseStyle}'."),
    };

    public static VolSurfaceDefinitionDraft Validate(VolSurfaceDefinitionDraft? draft, string? exerciseStyle)
    {
        if (draft is null) throw Invalid("Supply the volatility surface definition terms.");
        var code = draft.Code?.Trim() ?? "";
        if (!CodePattern().IsMatch(code))
            throw Invalid("Use a lowercase code of 1 to 64 characters starting with a letter (letters, digits, '.', '_' or '-').");
        var name = draft.Name?.Trim() ?? "";
        if (name.Length is < 1 or > 80)
            throw Invalid("State a definition name of 1 to 80 characters.");
        var product = draft.ProductCode?.Trim() ?? "";
        if (product.Length is < 1 or > 64)
            throw Invalid("Select an exact listed futures option product.");
        var model = VolModels.Require(draft.ModelId ?? "");
        var expectedSolver = SolverPolicyFor(exerciseStyle);
        if (draft.SolverPolicy != expectedSolver)
            throw Invalid($"Select solver policy '{expectedSolver}' for exercise style '{exerciseStyle}'.");
        var wingRule = VolTransportWingRules.ValidateOptional(draft.TransportWingRule);
        var arbitragePolicy = VolArbitragePolicies.ValidateForModel(model.Id, draft.ArbitragePolicy);
        var (strikeInterpolation, strikeExtrapolation, timeInterpolation) = VolCoordinatePolicies.Validate(
            arbitragePolicy, draft.StrikeInterpolationPolicy, draft.StrikeExtrapolationPolicy, draft.TimeInterpolationPolicy);
        return new(code, name, product, model.Id, expectedSolver, wingRule, arbitragePolicy,
            strikeInterpolation, strikeExtrapolation, timeInterpolation);
    }

    private static MarketDataException Invalid(string message) => new("vol_surface_definition", message);
}
