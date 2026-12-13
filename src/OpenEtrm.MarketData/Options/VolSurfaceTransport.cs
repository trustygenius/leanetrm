using System.Text.Json.Serialization;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Options;

/// <summary>Canonical identity of one expiry slice on a fitted volatility surface (D512 Increment 5 / D528).</summary>
public sealed record SurfaceSliceKey
{
    private readonly DateTimeOffset expiryAt;

    public SurfaceSliceKey(DateTimeOffset ExpiryAt, string UnderlyingCode)
    {
        expiryAt = ExpiryAt.ToUniversalTime();
        this.UnderlyingCode = UnderlyingCode;
    }

    public DateTimeOffset ExpiryAt
    {
        get => expiryAt;
        init => expiryAt = value.ToUniversalTime();
    }

    public string UnderlyingCode { get; init; }
}

/// <summary>Coordinate rule on a volatility surface slice: listed option anchor strike K, ATM forward (k = 0), or off-anchor OTC coordinate (K, T).</summary>
public enum SurfaceCoordinateKind
{
    ListedAnchor = 0,
    AtmForward = 1,
    OffAnchor = 2,
}

/// <summary>One same-underlying bracketing slice behind a time-interpolated off-anchor OTC volatility coordinate (D512 Increment 7 / D575).</summary>
public sealed record SurfaceTimeBracketEndpoint(
    SurfaceSliceKey Slice,
    LatticeDecimal YearFraction,
    LatticeDecimal BaseVolatility,
    string ExpiryStatus,
    SmileParameters? Parameters,
    LatticeDecimal? MinFittedLogMoneyness,
    LatticeDecimal? MaxFittedLogMoneyness);

/// <summary>Two strictly same-underlying bracketing slices (T1 &lt; T &lt; T2) for linear total-variance time interpolation and smooth scenario shifts (D512 Increment 7 / D575).</summary>
public sealed record SurfaceTimeBracketTransport(
    SurfaceTimeBracketEndpoint First,
    SurfaceTimeBracketEndpoint Second,
    LatticeDecimal TargetYearFraction);

/// <summary>
/// Scenario-owned smooth smile-transport and slice metadata attached to a surface-backed volatility input (D512 Increment 3 / D522; Increment 5 / D528; Increment 6 SVI; Increment 7 OTC; Increment 8A / D537).
/// Kept invisible to instruments (Principle 1): pricers read only PricingInputs.Volatility while ConnectedScenario performs transport and model-parameter shifts.
/// </summary>
public sealed record SurfaceSliceTransport(
    CurveRequest? Underlying,
    LatticeDecimal BaseFutures,
    ExactDecimal Strike,
    string ModelId,
    string ExpiryStatus,
    SmileParameters? Parameters,
    LatticeDecimal? MinFittedLogMoneyness,
    LatticeDecimal? MaxFittedLogMoneyness,
    string? WingRule)
{
    public SurfaceSliceKey? Slice { get; init; }
    public SurfaceCoordinateKind CoordinateKind { get; init; } = SurfaceCoordinateKind.ListedAnchor;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LatticeDecimal? YearFraction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceTimeBracketTransport? TimeBracket { get; init; }

    public bool MatchesSlice(SurfaceSliceKey slice) =>
        Slice == slice || (TimeBracket is { } bracket && (bracket.First.Slice == slice || bracket.Second.Slice == slice));

    public IEnumerable<SurfaceSliceKey> AffectedSlices()
    {
        if (Slice is { } single) yield return single;
        if (TimeBracket is { } bracket)
        {
            if (bracket.First.Slice != Slice) yield return bracket.First.Slice;
            if (bracket.Second.Slice != Slice && bracket.Second.Slice != bracket.First.Slice) yield return bracket.Second.Slice;
        }
    }

    internal SurfaceSliceTransport ForEndpoint(SurfaceTimeBracketEndpoint endpoint) =>
        new(Underlying, BaseFutures, Strike, ModelId, endpoint.ExpiryStatus, endpoint.Parameters,
            endpoint.MinFittedLogMoneyness, endpoint.MaxFittedLogMoneyness, WingRule)
        {
            Slice = endpoint.Slice,
            CoordinateKind = SurfaceCoordinateKind.OffAnchor,
            YearFraction = endpoint.YearFraction,
        };
}

/// <summary>
/// Smooth sticky-moneyness smile transport, model-parameter shift evaluation, time-bracketed OTC blending, and fixed-strike / fixed-moneyness P&amp;L volatility movement helpers (D512 Increments 3, 5, 6, 7, 8A).
/// </summary>
public static class VolSurfaceTransport
{
    private static readonly LatticeDecimal Zero = LatticeDecimal.Parse("0");

    /// <summary>
    /// Validates that a volatility input belongs to a fitted surface expiry and supports model-parameter shifts.
    /// Refuses missing surface provenance, unfitted/gap expiries (vol_model_param_unfitted), and unknown parameters (vol_model_param).
    /// </summary>
    public static (SurfaceSliceTransport Transport, IVolModel Model, VolModelParameterSpec Spec) RequireModelParameter(
        SurfaceSliceTransport? transport, string parameter)
    {
        if (transport is null)
            throw new MarketDataException("vol_surface_shock_policy",
                "Model-parameter volatility surface shifts require surface-backed valuation.");
        var model = VolModels.Require(transport.ModelId);
        var spec = model.RequireParameter(parameter);
        if (transport.TimeBracket is { } bracket)
        {
            _ = RequireModelParameter(transport.ForEndpoint(bracket.First), parameter);
            _ = RequireModelParameter(transport.ForEndpoint(bracket.Second), parameter);
            return (transport, model, spec);
        }
        if (transport.ExpiryStatus != "fitted" || transport.Parameters is null)
            throw new MarketDataException("vol_model_param_unfitted",
                "The targeted volatility surface expiry is not fitted; model-parameter shifts refuse unfitted expiries without fallback.");
        if (!model.HasValidParameters(transport.Parameters))
            throw new MarketDataException("vol_surface_stale",
                "The stored smile parameters do not match the volatility surface model.");
        if (model.RequiresYearFraction && (transport.YearFraction is not { } yf || yf.CompareTo(Zero) <= 0))
            throw new MarketDataException("vol_surface_stale",
                "The volatility surface model requires a positive stored expiry year fraction for model-parameter shifts.");
        if (transport.CoordinateKind is SurfaceCoordinateKind.ListedAnchor or SurfaceCoordinateKind.OffAnchor &&
            (transport.BaseFutures.CompareTo(Zero) <= 0 || transport.Strike.CompareTo(default) <= 0))
            throw new MarketDataException("scenario_volatility",
                "Model-parameter volatility surface shifts require positive base futures and strike coordinates.");
        return (transport, model, spec);
    }

    /// <summary>
    /// Computes one model-parameter shift increment sigma_hat(k_eval; p') - sigma_hat(k_eval; p) in exact rational arithmetic.
    /// For AtmForward coordinates, evaluates at exact k = 0.
    /// For ListedAnchor and OffAnchor coordinates, evaluates at k' = ln(K / F') when scenarioFutures is supplied (sticky_moneyness_model_v1), otherwise at k_0 = ln(K / F_0).
    /// </summary>
    public static SignedRatio ModelParameterDelta(
        SurfaceSliceTransport? transport,
        SmileParameters? runningParameters,
        string parameter,
        ExactDecimal size,
        LatticeDecimal? scenarioFutures,
        out SmileParameters nextParameters)
    {
        var (valid, model, _) = RequireModelParameter(transport, parameter);
        var current = runningParameters ?? valid.Parameters!;
        LatticeDecimal k;
        if (valid.CoordinateKind == SurfaceCoordinateKind.AtmForward)
        {
            k = Zero;
        }
        else
        {
            var referenceFutures = scenarioFutures ?? valid.BaseFutures;
            if (referenceFutures.CompareTo(Zero) <= 0)
                throw new MarketDataException("scenario_volatility",
                    "Model-parameter volatility evaluation requires a positive underlying futures price.");
            k = (LatticeDecimal.From(valid.Strike) / referenceFutures).Ln();
        }
        nextParameters = model.ShiftParameter(current, parameter, LatticeDecimal.From(size));
        var hatCurr = model.Evaluate(current, k, valid.YearFraction);
        var hatNext = model.Evaluate(nextParameters, k, valid.YearFraction);
        if (hatCurr.CompareTo(Zero) <= 0 || hatNext.CompareTo(Zero) <= 0)
            throw new MarketDataException("scenario_volatility",
                "Model-parameter volatility shift produced a non-positive smile volatility.");
        var delta = hatNext - hatCurr;
        if (delta == Zero) return SignedRatio.Zero;
        if (!SignedRatio.TryParse(delta.ToString(), out var ratio))
            throw new MarketDataException("scenario_volatility", "Unable to represent the model-parameter volatility increment as an exact rational.");
        return ratio;
    }

    /// <summary>
    /// Validates that a volatility input can participate in sticky_moneyness_model_v1.
    /// Refuses missing surface provenance, missing definition wing rule, unfitted/gap expiries, and out-of-range
    /// OffAnchor/AtmForward coordinates under wing rule 'refuse' even at base PV.
    /// For time-bracketed OTC coordinates, validates both same-underlying bracketing slices.
    /// </summary>
    public static SurfaceSliceTransport RequireStickyMoneyness(SurfaceSliceTransport? transport)
    {
        if (transport is null)
            throw new MarketDataException("vol_dynamics_policy",
                "Sticky-moneyness volatility dynamics require surface-backed option valuation.");
        if (transport.TimeBracket is { } bracket)
        {
            if (transport.Underlying is null || transport.BaseFutures.CompareTo(Zero) <= 0 || transport.Strike.CompareTo(default) <= 0)
                throw new MarketDataException("scenario_volatility",
                    "Sticky-moneyness smile transport requires positive base futures and option strike prices.");
            _ = RequireStickyMoneyness(transport.ForEndpoint(bracket.First));
            _ = RequireStickyMoneyness(transport.ForEndpoint(bracket.Second));
            return transport;
        }
        if (transport.WingRule is null)
            throw new MarketDataException("vol_dynamics_wing_rule_missing",
                "The bound volatility surface definition does not declare a transport wing rule; configure model continuation or refuse out-of-range before using sticky-moneyness dynamics.");
        if (transport.WingRule is not (VolTransportWingRules.ModelContinuation or VolTransportWingRules.Refuse))
            throw new MarketDataException("vol_dynamics_wing_rule_missing",
                "The bound volatility surface definition carries an unsupported transport wing rule.");
        if (transport.ExpiryStatus != "fitted" || transport.Parameters is null ||
            transport.MinFittedLogMoneyness is null || transport.MaxFittedLogMoneyness is null ||
            transport.MinFittedLogMoneyness.Value.CompareTo(transport.MaxFittedLogMoneyness.Value) > 0)
            throw new MarketDataException("vol_dynamics_unfitted",
                "The bound volatility surface expiry is not fitted; sticky-moneyness dynamics do not fall back to sticky strike.");
        if (transport.CoordinateKind == SurfaceCoordinateKind.AtmForward)
        {
            if (transport.WingRule == VolTransportWingRules.Refuse &&
                (Zero.CompareTo(transport.MinFittedLogMoneyness.Value) < 0 || Zero.CompareTo(transport.MaxFittedLogMoneyness.Value) > 0))
                throw new MarketDataException("vol_dynamics_wing_refused",
                    "The ATM forward log-moneyness lies outside the expiry's fitted strike range under the definition's refuse transport wing rule.");
        }
        else
        {
            if (transport.Underlying is null || transport.BaseFutures.CompareTo(Zero) <= 0 || transport.Strike.CompareTo(default) <= 0)
                throw new MarketDataException("scenario_volatility",
                    "Sticky-moneyness smile transport requires positive base futures and option strike prices.");
            if (transport.CoordinateKind == SurfaceCoordinateKind.OffAnchor && transport.WingRule == VolTransportWingRules.Refuse)
            {
                var kBase = (LatticeDecimal.From(transport.Strike) / transport.BaseFutures).Ln();
                if (kBase.CompareTo(transport.MinFittedLogMoneyness.Value) < 0 || kBase.CompareTo(transport.MaxFittedLogMoneyness.Value) > 0)
                    throw new MarketDataException("vol_dynamics_wing_refused",
                        "The off-anchor strike lies outside the expiry's fitted strike range under the definition's refuse transport wing rule.");
            }
        }
        var model = VolModels.Require(transport.ModelId);
        if (!model.HasValidParameters(transport.Parameters))
            throw new MarketDataException("vol_surface_stale",
                "The stored smile parameters do not match the volatility surface model.");
        if (model.RequiresYearFraction && (transport.YearFraction is not { } yf || yf.CompareTo(Zero) <= 0))
            throw new MarketDataException("vol_surface_stale",
                "The volatility surface model requires a positive stored expiry year fraction for sticky-moneyness transport.");
        return transport;
    }

    /// <summary>
    /// Computes the smooth smile transport increment delta_hat = sigma_hat(k') - sigma_hat(k) for a scenario futures price F'.
    /// For time-bracketed OTC coordinates, transports both endpoints smoothly and returns the blended volatility change.
    /// Returns 0 for AtmForward coordinates (k' = k_0 = 0) and when F' == F_0 (after validating the slice is fitted and has a wing rule).
    /// </summary>
    public static LatticeDecimal SmileSlide(SurfaceSliceTransport transport, LatticeDecimal scenarioFutures)
    {
        var valid = RequireStickyMoneyness(transport);
        if (valid.CoordinateKind == SurfaceCoordinateKind.AtmForward) return Zero;
        if (scenarioFutures.CompareTo(Zero) <= 0)
            throw new MarketDataException("scenario_volatility",
                "Sticky-moneyness smile transport requires a positive scenario underlying futures price.");
        if (scenarioFutures == valid.BaseFutures) return Zero;

        if (valid.TimeBracket is { } bracket)
        {
            var s1 = bracket.First.BaseVolatility + SmileSlide(valid.ForEndpoint(bracket.First), scenarioFutures);
            var s2 = bracket.Second.BaseVolatility + SmileSlide(valid.ForEndpoint(bracket.Second), scenarioFutures);
            if (s1.CompareTo(Zero) <= 0 || s2.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_dynamics_nonpositive",
                    "Sticky-moneyness smile transport produced a non-positive bracketing volatility at the shocked futures price.");
            var baseBlended = LatticeDecimal.Parse(BlendTimeBracketRatio(bracket, bracket.First.BaseVolatility, bracket.Second.BaseVolatility).Format(30, MidpointRounding.ToEven));
            var shockedBlended = LatticeDecimal.Parse(BlendTimeBracketRatio(bracket, s1, s2).Format(30, MidpointRounding.ToEven));
            return shockedBlended - baseBlended;
        }

        var model = VolModels.Require(valid.ModelId);
        var strike = LatticeDecimal.From(valid.Strike);
        var kBase = (strike / valid.BaseFutures).Ln();
        var kShocked = (strike / scenarioFutures).Ln();
        var kMin = valid.MinFittedLogMoneyness!.Value;
        var kMax = valid.MaxFittedLogMoneyness!.Value;
        var outOfRange = kBase.CompareTo(kMin) < 0 || kBase.CompareTo(kMax) > 0
            || kShocked.CompareTo(kMin) < 0 || kShocked.CompareTo(kMax) > 0;
        if (outOfRange && valid.WingRule == VolTransportWingRules.Refuse)
            throw new MarketDataException("vol_dynamics_wing_refused",
                "The shocked log-moneyness moved outside the expiry's fitted strike range under the definition's refuse transport wing rule.");

        var hatBase = model.Evaluate(valid.Parameters!, kBase, valid.YearFraction);
        var hatShocked = model.Evaluate(valid.Parameters!, kShocked, valid.YearFraction);
        if (hatBase.CompareTo(Zero) <= 0 || hatShocked.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_dynamics_nonpositive",
                "Smooth model continuation evaluated to a non-positive volatility at the transported moneyness.");
        return hatShocked - hatBase;
    }

    /// <summary>
    /// Computes the transported anchor volatility sigma_base + sigma_hat(k') - sigma_hat(k) in exact rational arithmetic.
    /// For time-bracketed OTC coordinates, transports both same-underlying slices smoothly and blends their total implied variances linearly in T.
    /// </summary>
    public static SignedRatio TransportVolatility(VolatilityInput input, LatticeDecimal scenarioFutures)
    {
        ArgumentNullException.ThrowIfNull(input);
        var transport = RequireStickyMoneyness(input.Transport);
        if (transport.CoordinateKind == SurfaceCoordinateKind.AtmForward) return input.Ratio;
        if (transport.TimeBracket is { } bracket)
        {
            if (scenarioFutures.CompareTo(Zero) <= 0)
                throw new MarketDataException("scenario_volatility",
                    "Sticky-moneyness smile transport requires a positive scenario underlying futures price.");
            if (scenarioFutures == transport.BaseFutures) return input.Ratio;
            var s1 = bracket.First.BaseVolatility + SmileSlide(transport.ForEndpoint(bracket.First), scenarioFutures);
            var s2 = bracket.Second.BaseVolatility + SmileSlide(transport.ForEndpoint(bracket.Second), scenarioFutures);
            if (s1.CompareTo(Zero) <= 0 || s2.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_dynamics_nonpositive",
                    "Sticky-moneyness smile transport produced a non-positive bracketing volatility at the shocked futures price.");
            return BlendTimeBracketRatio(bracket, s1, s2);
        }
        var slide = SmileSlide(transport, scenarioFutures);
        if (slide == Zero) return input.Ratio;
        if (!SignedRatio.TryParse(slide.ToString(), out var slideRatio))
            throw new MarketDataException("scenario_volatility", "Unable to represent the transported smile increment as an exact rational.");
        var transported = input.Ratio + slideRatio;
        if (transported.Numerator.Sign <= 0)
            throw new MarketDataException("vol_dynamics_nonpositive",
                "Sticky-moneyness smile transport produced a non-positive volatility at the shocked futures price.");
        return transported;
    }

    /// <summary>
    /// Blends two same-underlying bracketing slice volatilities (sigma1 at T1, sigma2 at T2) linearly in total implied variance
    /// w(T) = w1 + ((T - T1) / (T2 - T1)) * (w2 - w1), returning sigma(T) = sqrt(w(T) / T) as an exact 30-place SignedRatio.
    /// </summary>
    public static SignedRatio BlendTimeBracketRatio(SurfaceTimeBracketTransport bracket, LatticeDecimal sigma1, LatticeDecimal sigma2)
    {
        if (sigma1.CompareTo(Zero) <= 0 || sigma2.CompareTo(Zero) <= 0)
            throw new MarketDataException("scenario_volatility",
                "A shifted bracketing slice volatility must remain strictly positive.");
        var t1 = bracket.First.YearFraction;
        var t2 = bracket.Second.YearFraction;
        var t = bracket.TargetYearFraction;
        if (t1.CompareTo(Zero) <= 0 || t.CompareTo(t1) <= 0 || t2.CompareTo(t) <= 0)
            throw new MarketDataException("vol_surface_stale",
                "Time-bracketed volatility transport requires strictly increasing positive year fractions.");
        var w1 = sigma1 * sigma1 * t1;
        var w2 = sigma2 * sigma2 * t2;
        var alpha = (t - t1) / (t2 - t1);
        var w = w1 + alpha * (w2 - w1);
        if (w.CompareTo(Zero) <= 0)
            throw new MarketDataException("scenario_volatility",
                "Interpolated total implied variance became non-positive under the volatility scenario.");
        var sigma = (w / t).Sqrt();
        if (sigma.CompareTo(Zero) <= 0 || !SignedRatio.TryParse(sigma.ToString(), out var ratio) || ratio.Numerator.Sign <= 0)
            throw new MarketDataException("scenario_volatility",
                "Unable to represent the time-interpolated scenario volatility as a positive exact decimal.");
        return ratio;
    }

    /// <summary>
    /// Computes a continuing option series' exact volatility movement for P&amp;L attribution under the selected volatility dynamics.
    /// Under sticky_strike_v1: sigma_close - sigma_open (fixed strike).
    /// Under sticky_moneyness_model_v1: sigma_close - TransportVolatility(opening, closingFutures) (fixed moneyness, supporting single-slice and time-bracketed OTC coordinates).
    /// </summary>
    public static PnlVolatilityMovement VolatilityMovement(
        string axis,
        VolatilityInput opening,
        LatticeDecimal? closingVolatility,
        LatticeDecimal? closingFutures,
        string dynamics)
    {
        ArgumentNullException.ThrowIfNull(opening);
        var selected = VolSurfaceDynamics.Require(dynamics);
        if (string.IsNullOrWhiteSpace(axis))
            throw new MarketDataException("pnl_factor_movement", "Supply an explicit volatility sensitivity axis identity.");

        if (selected == VolSurfaceDynamics.StickyMoneynessModel)
            _ = RequireStickyMoneyness(opening.Transport);

        if (closingVolatility is not { } sigmaClose)
            return new(axis, opening.Id, selected, opening.Value, null, null, null, TradingPnlAttribution.ClosingVolatilityUnavailable);

        if (!SignedRatio.TryParse(sigmaClose.ToString(), out var closeRatio) || closeRatio.Numerator.Sign <= 0)
            throw new MarketDataException("volatility_input", "Closing anchor volatility must be a positive exact decimal.");

        if (selected == VolSurfaceDynamics.StickyStrike)
        {
            var change = closeRatio - opening.Ratio;
            return new(axis, opening.Id, selected, opening.Value, sigmaClose.ToString(), "0", FormatExactDelta(change), null);
        }

        if (closingFutures is not { } fClose)
            return new(axis, opening.Id, selected, opening.Value, sigmaClose.ToString(), null, null, TradingPnlAttribution.ClosingPriceUnavailable);

        var transported = TransportVolatility(opening, fClose);
        var slideRatio = transported - opening.Ratio;
        var effective = closeRatio - transported;
        return new(axis, opening.Id, selected, opening.Value, sigmaClose.ToString(), FormatExactDelta(slideRatio), FormatExactDelta(effective), null);
    }

    private static string FormatExactDelta(SignedRatio value) =>
        value.Numerator.IsZero ? "0" : value.Format(30, MidpointRounding.ToEven);
}
