using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Options;

/// <summary>Exact off-anchor / OTC coordinate query on a bound listed volatility surface (D512 Increment 7 / D575).</summary>
public sealed record SurfaceCoordinateQuery(string UnderlyingCode, ExactDecimal Strike, DateTimeOffset ExpiryAt);

/// <summary>Per-slice evidence recorded when resolving an off-anchor coordinate on one or two same-underlying slices.</summary>
public sealed record SurfaceCoordinateSliceEvidence(
    DateTimeOffset ExpiryAt,
    string UnderlyingCode,
    LatticeDecimal YearFraction,
    LatticeDecimal Volatility,
    LatticeDecimal TotalVariance,
    string StrikeMode,
    bool Extrapolated,
    ImmutableArray<ExactDecimal> BracketingStrikes);

/// <summary>Resolved off-anchor / OTC volatility coordinate with explicit strike/time provenance and scenario transport metadata.</summary>
public sealed record SurfaceCoordinateResult(
    string UnderlyingCode,
    ExactDecimal Strike,
    DateTimeOffset ExpiryAt,
    LatticeDecimal Futures,
    LatticeDecimal YearFraction,
    LatticeDecimal LogMoneyness,
    LatticeDecimal Volatility,
    LatticeDecimal TotalVariance,
    string StrikeMode,
    bool Extrapolated,
    ImmutableArray<ExactDecimal> BracketingStrikes,
    string TimeMode,
    ImmutableArray<SurfaceCoordinateSliceEvidence> BracketingExpiries,
    SurfaceSliceTransport Transport);

/// <summary>
/// Pure 30-place LatticeDecimal off-anchor / OTC volatility surface coordinate resolver (D512 Increment 7 / D575).
/// Supports explicit strike interpolation (none, total_variance_linear_v1, residual_cubic_spline_v1),
/// explicit strike extrapolation (refuse, flat_variance_v1, model_continuation_v1), and strictly same-underlying
/// time interpolation (none, total_variance_linear_v1) with zero silent defaults or cross-delivery-month blending.
/// </summary>
public static class VolSurfaceCoordinates
{
    public const string ExactOtmAnchorMode = "exact_otm_anchor";
    public const string ExtrapolatedFlatVarianceMode = "extrapolated_flat_variance_v1";
    public const string ExtrapolatedModelContinuationMode = "extrapolated_model_continuation_v1";
    public const string ExactSliceTimeMode = "exact_slice";

    private static readonly LatticeDecimal Zero = LatticeDecimal.Parse("0");
    private static readonly LatticeDecimal Two = LatticeDecimal.Parse("2");
    private static readonly LatticeDecimal Six = LatticeDecimal.Parse("6");

    private sealed record OtmNode(ExactDecimal Strike, LatticeDecimal LogMoneyness, LatticeDecimal Volatility, LatticeDecimal TotalVariance);

    private sealed record SingleSliceEvaluation(
        SurfaceExpiry Expiry,
        LatticeDecimal Futures,
        LatticeDecimal YearFraction,
        LatticeDecimal LogMoneyness,
        LatticeDecimal Volatility,
        LatticeDecimal TotalVariance,
        string StrikeMode,
        bool Extrapolated,
        ImmutableArray<ExactDecimal> BracketingStrikes,
        LatticeDecimal MinNodeK,
        LatticeDecimal MaxNodeK);

    /// <summary>
    /// Resolves the exact annualized volatility, total implied variance, and smooth scenario transport metadata at an
    /// arbitrary off-anchor (UnderlyingCode, Strike, ExpiryAt) coordinate on a bound volatility surface.
    /// </summary>
    public static SurfaceCoordinateResult Resolve(BoundVolSurface surface, SurfaceCoordinateQuery query, CurveRequest? underlying = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query.UnderlyingCode) || query.UnderlyingCode.Trim() != query.UnderlyingCode)
            throw new MarketDataException("vol_surface_coord_input", "State an exact underlying futures series code.");
        if (query.Strike.CompareTo(default) <= 0)
            throw new MarketDataException("vol_surface_coord_input", "Strike must be strictly positive.");
        if (surface.InputsRevised)
            throw new MarketDataException("vol_surface_stale",
                "The stored volatility surface inputs have been revised; refit the surface before resolving coordinates.");
        if (surface.Result is null || surface.Result.Expiries.IsDefault || surface.Result.Series.IsDefault)
            throw new MarketDataException("vol_surface_stale",
                "The bound volatility surface is missing its stored expiry or series payload.");
        if (surface.ModelId != surface.Result.ModelId)
            throw new MarketDataException("vol_surface_stale",
                "The bound volatility surface definition model does not match the stored fitted surface model.");

        var numerical = OptionNumericalPolicies.Require(surface.SolverPolicy);
        if (numerical.DayCount != OptionNumericalPolicies.ActualOver365FixedInstant)
            throw new MarketDataException("vol_surface_stale",
                "Off-anchor coordinate resolution requires a supported fixed-instant year-fraction day count.");

        var valuationUtc = surface.ValuationAt.ToUniversalTime();
        var targetUtc = query.ExpiryAt.ToUniversalTime();
        if (targetUtc <= valuationUtc)
            throw new MarketDataException("vol_surface_coord_expired",
                "Target expiry must lie strictly after the surface valuation instant.");

        var strikePolicy = VolStrikeInterpolationPolicies.ValidateOptional(surface.StrikeInterpolationPolicy);
        var extrapPolicy = VolStrikeExtrapolationPolicies.ValidateOptional(surface.StrikeExtrapolationPolicy);
        var timePolicy = VolTimeInterpolationPolicies.ValidateOptional(surface.TimeInterpolationPolicy);
        if (strikePolicy is null)
            throw new MarketDataException("vol_surface_strike_interpolation_unconfigured",
                "This surface definition does not configure a strike interpolation policy.");

        // Validate policy consistency (enforces strike extrapolation requirement, time-requires-strike, and arbitrage=refuse guardrail).
        _ = VolCoordinatePolicies.Validate(surface.ArbitragePolicy, strikePolicy, extrapPolicy, timePolicy);
        VolSurfaceArbitrage.RequirePricingPolicy(surface);

        var model = VolModels.Require(surface.ModelId);
        var sameUnderlying = surface.Result.Expiries
            .Where(e => e.UnderlyingCode == query.UnderlyingCode)
            .OrderBy(e => e.ExpiryAt.ToUniversalTime())
            .ToArray();
        if (sameUnderlying.Length == 0)
            throw new MarketDataException("vol_surface_slice_missing",
                "The volatility surface has no expiry slices for the selected underlying futures series.");

        for (var i = 1; i < sameUnderlying.Length; i++)
        {
            if (sameUnderlying[i].ExpiryAt.ToUniversalTime() == sameUnderlying[i - 1].ExpiryAt.ToUniversalTime())
                throw new MarketDataException("vol_surface_slice_ambiguous",
                    "The volatility surface contains duplicate slices for the same underlying expiry.");
        }

        var exactMatch = sameUnderlying.FirstOrDefault(e => e.ExpiryAt.ToUniversalTime() == targetUtc);
        if (exactMatch is not null)
        {
            var expectedT = AmericanFuturesOptionModel.YearFraction(valuationUtc, targetUtc, numerical);
            var eval = EvaluateStrikeOnSlice(surface, model, exactMatch, expectedT, query.Strike, strikePolicy, extrapPolicy);
            var sliceKey = new SurfaceSliceKey(exactMatch.ExpiryAt.ToUniversalTime(), exactMatch.UnderlyingCode);
            var evidence = new SurfaceCoordinateSliceEvidence(
                sliceKey.ExpiryAt, sliceKey.UnderlyingCode, eval.YearFraction, eval.Volatility, eval.TotalVariance,
                eval.StrikeMode, eval.Extrapolated, eval.BracketingStrikes);
            var transport = new SurfaceSliceTransport(
                underlying,
                eval.Futures,
                query.Strike,
                surface.ModelId,
                eval.Expiry.Status,
                eval.Expiry.Parameters,
                eval.MinNodeK,
                eval.MaxNodeK,
                surface.TransportWingRule)
            {
                Slice = sliceKey,
                CoordinateKind = SurfaceCoordinateKind.OffAnchor,
                YearFraction = eval.YearFraction,
            };
            return new SurfaceCoordinateResult(
                query.UnderlyingCode, query.Strike, targetUtc, eval.Futures, eval.YearFraction, eval.LogMoneyness,
                eval.Volatility, eval.TotalVariance, eval.StrikeMode, eval.Extrapolated, eval.BracketingStrikes,
                ExactSliceTimeMode, [evidence], transport);
        }

        // Target expiry does not match an exact listed slice on query.UnderlyingCode -> apply explicit time interpolation policy.
        if (timePolicy is null)
            throw new MarketDataException("vol_surface_time_interpolation_unconfigured",
                "This surface definition does not configure a same-underlying time interpolation policy.");
        if (timePolicy == VolTimeInterpolationPolicies.None)
            throw new MarketDataException("vol_surface_time_interpolation_none",
                "The requested expiry does not match a listed expiry on this underlying and time interpolation is set to listed expiries only.");

        // Strictly same-underlying bracketing across live non-expired slices (never skipping broken interior slices or borrowing other delivery months).
        var liveSameUnderlying = sameUnderlying
            .Where(e => e.Status != "option_expired" && e.ExpiryAt.ToUniversalTime() > valuationUtc)
            .ToArray();
        if (liveSameUnderlying.Length < 2)
            throw new MarketDataException("vol_surface_time_bracket_missing",
                "Same-underlying time interpolation requires two live bracketing expiries sharing the exact same underlying futures contract; distinct delivery months are never interpolated.");

        var before = liveSameUnderlying.LastOrDefault(e => e.ExpiryAt.ToUniversalTime() < targetUtc);
        var after = liveSameUnderlying.FirstOrDefault(e => e.ExpiryAt.ToUniversalTime() > targetUtc);
        if (before is null || after is null)
            throw new MarketDataException("vol_surface_time_extrapolation_refused",
                "The requested expiry lies outside the listed expiry range for this underlying; time extrapolation is refused.");

        var beforeUtc = before.ExpiryAt.ToUniversalTime();
        var afterUtc = after.ExpiryAt.ToUniversalTime();
        var expectedT1 = AmericanFuturesOptionModel.YearFraction(valuationUtc, beforeUtc, numerical);
        var expectedT2 = AmericanFuturesOptionModel.YearFraction(valuationUtc, afterUtc, numerical);
        var targetYearFraction = AmericanFuturesOptionModel.YearFraction(valuationUtc, targetUtc, numerical);

        var eval1 = EvaluateStrikeOnSlice(surface, model, before, expectedT1, query.Strike, strikePolicy, extrapPolicy);
        var eval2 = EvaluateStrikeOnSlice(surface, model, after, expectedT2, query.Strike, strikePolicy, extrapPolicy);

        if (eval1.Futures != eval2.Futures)
            throw new MarketDataException("vol_surface_stale",
                "Same-underlying bracketing slices disagree on the underlying futures price.");

        var t1 = eval1.YearFraction;
        var t2 = eval2.YearFraction;
        if (targetYearFraction.CompareTo(t1) <= 0 || t2.CompareTo(targetYearFraction) <= 0)
            throw new MarketDataException("vol_surface_stale",
                "Stored slice year fractions are inconsistent with the target expiry year fraction.");

        // Enforce same-underlying calendar total variance monotonicity w(k, T2) >= w(k, T1).
        if (eval2.TotalVariance.CompareTo(eval1.TotalVariance) < 0)
            throw new MarketDataException("vol_surface_calendar_arbitrage",
                "Same-underlying total implied variance decreased between bracketing expiries at the target strike.");

        var alpha = (targetYearFraction - t1) / (t2 - t1);
        var totalVariance = eval1.TotalVariance + alpha * (eval2.TotalVariance - eval1.TotalVariance);
        if (totalVariance.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Time-interpolated total implied variance must remain strictly positive.");
        var volatility = (totalVariance / targetYearFraction).Sqrt();
        if (volatility.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Time-interpolated annualized volatility must remain strictly positive.");

        var slice1Key = new SurfaceSliceKey(beforeUtc, before.UnderlyingCode);
        var slice2Key = new SurfaceSliceKey(afterUtc, after.UnderlyingCode);
        var ev1 = new SurfaceCoordinateSliceEvidence(
            slice1Key.ExpiryAt, slice1Key.UnderlyingCode, eval1.YearFraction, eval1.Volatility, eval1.TotalVariance,
            eval1.StrikeMode, eval1.Extrapolated, eval1.BracketingStrikes);
        var ev2 = new SurfaceCoordinateSliceEvidence(
            slice2Key.ExpiryAt, slice2Key.UnderlyingCode, eval2.YearFraction, eval2.Volatility, eval2.TotalVariance,
            eval2.StrikeMode, eval2.Extrapolated, eval2.BracketingStrikes);

        var bracketTransport = new SurfaceTimeBracketTransport(
            new SurfaceTimeBracketEndpoint(slice1Key, eval1.YearFraction, eval1.Volatility, before.Status, before.Parameters, eval1.MinNodeK, eval1.MaxNodeK),
            new SurfaceTimeBracketEndpoint(slice2Key, eval2.YearFraction, eval2.Volatility, after.Status, after.Parameters, eval2.MinNodeK, eval2.MaxNodeK),
            targetYearFraction);

        var combinedStrikeMode = eval1.StrikeMode == eval2.StrikeMode ? eval1.StrikeMode : strikePolicy;
        var combinedExtrapolated = eval1.Extrapolated || eval2.Extrapolated;
        var combinedStrikes = eval1.BracketingStrikes.Concat(eval2.BracketingStrikes).Distinct().Order().ToImmutableArray();
        var intersectMin = eval1.MinNodeK.CompareTo(eval2.MinNodeK) >= 0 ? eval1.MinNodeK : eval2.MinNodeK;
        var intersectMax = eval1.MaxNodeK.CompareTo(eval2.MaxNodeK) <= 0 ? eval1.MaxNodeK : eval2.MaxNodeK;
        LatticeDecimal? combinedMinK = intersectMin.CompareTo(intersectMax) <= 0 ? intersectMin : null;
        LatticeDecimal? combinedMaxK = intersectMin.CompareTo(intersectMax) <= 0 ? intersectMax : null;
        var combinedStatus = before.Status != "fitted" ? before.Status : after.Status;

        var combinedTransport = new SurfaceSliceTransport(
            underlying,
            eval1.Futures,
            query.Strike,
            surface.ModelId,
            combinedStatus,
            null,
            combinedMinK,
            combinedMaxK,
            surface.TransportWingRule)
        {
            Slice = null,
            CoordinateKind = SurfaceCoordinateKind.OffAnchor,
            YearFraction = targetYearFraction,
            TimeBracket = bracketTransport,
        };

        return new SurfaceCoordinateResult(
            query.UnderlyingCode, query.Strike, targetUtc, eval1.Futures, targetYearFraction, eval1.LogMoneyness,
            volatility, totalVariance, combinedStrikeMode, combinedExtrapolated, combinedStrikes,
            VolTimeInterpolationPolicies.TotalVarianceLinear, [ev1, ev2], combinedTransport);
    }

    /// <summary>
    /// Resolves an off-anchor coordinate into a scenario-ready VolatilityInput participating in BookValuation,
    /// ConnectedScenario, parallel/per-slice/model-parameter shocks, and smooth sticky-moneyness transport.
    /// </summary>
    public static VolatilityInput CreateVolatilityInput(
        Guid inputId,
        BoundVolSurface surface,
        SurfaceCoordinateQuery query,
        CurveRequest? underlying = null)
    {
        var resolved = Resolve(surface, query, underlying);
        if (!SignedRatio.TryParse(resolved.Volatility.ToString(), out var ratio) || ratio.Numerator.Sign <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Resolved off-anchor volatility must be a positive exact decimal.");
        return new VolatilityInput(inputId, ratio.Format(30, MidpointRounding.ToEven), VolatilityInput.Annualized)
        {
            SurfaceId = surface.Source.SurfaceRevisionId,
            SourceKind = VolatilityInput.SurfaceOffAnchorSource,
            Transport = resolved.Transport,
        };
    }

    private static SingleSliceEvaluation EvaluateStrikeOnSlice(
        BoundVolSurface surface,
        IVolModel model,
        SurfaceExpiry expiry,
        LatticeDecimal expectedYearFraction,
        ExactDecimal targetStrike,
        string strikePolicy,
        string? extrapPolicy)
    {
        if (expiry.Status == "option_expired")
            throw new MarketDataException("vol_surface_coord_expired",
                "The matched expiry slice has expired.");
        if (expiry.Futures is not { } futures || futures.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_unfitted",
                "The matched expiry slice lacks a positive underlying futures price.");
        if (expiry.YearFraction is not { } yearFraction || yearFraction.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_unfitted",
                "The matched expiry slice lacks a positive stored year fraction.");
        if (yearFraction != expectedYearFraction)
            throw new MarketDataException("vol_surface_stale",
                "The stored expiry slice year fraction does not match the surface valuation instant and solver day count.");

        var expiryUtc = expiry.ExpiryAt.ToUniversalTime();
        var nodes = ExtractOtmAnchorNodes(surface.Result.Series, expiryUtc, expiry.UnderlyingCode, futures, yearFraction);
        if (nodes.Length == 0)
            throw new MarketDataException("vol_surface_coord_unfitted",
                "The matched expiry slice has no solved out-of-the-money anchor nodes.");

        var targetK = (LatticeDecimal.From(targetStrike) / futures).Ln();
        var minK = nodes[0].LogMoneyness;
        var maxK = nodes[^1].LogMoneyness;

        // Exact OTM anchor strike reproduction (zero drift, applies under all strike policies including 'none').
        foreach (var node in nodes)
        {
            if (node.Strike == targetStrike)
            {
                return new SingleSliceEvaluation(
                    expiry, futures, yearFraction, node.LogMoneyness, node.Volatility, node.TotalVariance,
                    ExactOtmAnchorMode, false, [node.Strike], minK, maxK);
            }
        }

        if (strikePolicy == VolStrikeInterpolationPolicies.None)
            throw new MarketDataException("vol_surface_strike_interpolation_none",
                "The requested strike is not a solved out-of-the-money anchor and strike interpolation is set to listed anchors only.");

        // Enforce policy prerequisites unconditionally BEFORE out-of-range dispatch so unfitted or single-anchor slices
        // cannot bypass requirements via flat_variance_v1 wing extrapolation.
        if (strikePolicy == VolStrikeInterpolationPolicies.TotalVarianceLinear)
        {
            if (nodes.Length < 2)
                throw new MarketDataException("vol_surface_coord_unfitted",
                    "Linear total-variance strike interpolation requires at least two solved out-of-the-money anchors on the slice.");
        }
        else if (strikePolicy == VolStrikeInterpolationPolicies.ResidualCubicSpline)
        {
            RequireFittedSlice(model, expiry);
            if (nodes.Length < 3)
                throw new MarketDataException("vol_surface_coord_unfitted",
                    "Residual cubic spline strike interpolation requires at least three solved out-of-the-money anchors on the slice.");
        }
        else
        {
            throw new MarketDataException("vol_surface_definition", "Unsupported strike interpolation policy.");
        }

        // Exact strike range test eliminates 30-digit Ln rounding-tie bypasses on wing boundaries.
        if (targetStrike.CompareTo(nodes[0].Strike) < 0 || targetStrike.CompareTo(nodes[^1].Strike) > 0)
        {
            var edge = targetStrike.CompareTo(nodes[0].Strike) < 0 ? nodes[0] : nodes[^1];
            return ExtrapolateStrike(model, expiry, futures, yearFraction, targetK, edge, strikePolicy, extrapPolicy!, minK, maxK);
        }

        // Strictly inside (nodes[0].Strike, nodes[^1].Strike) with nodes.Length >= 2 -> locate bracketing OTM anchors.
        var idx = 0;
        while (idx + 1 < nodes.Length - 1 && targetStrike.CompareTo(nodes[idx + 1].Strike) > 0)
            idx++;
        var lower = nodes[idx];
        var upper = nodes[idx + 1];

        if (strikePolicy == VolStrikeInterpolationPolicies.TotalVarianceLinear)
        {
            var theta = (targetK - lower.LogMoneyness) / (upper.LogMoneyness - lower.LogMoneyness);
            var w = lower.TotalVariance + theta * (upper.TotalVariance - lower.TotalVariance);
            if (w.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_surface_coord_nonpositive",
                    "Interpolated total implied variance must be strictly positive.");
            var sigma = (w / yearFraction).Sqrt();
            if (sigma.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_surface_coord_nonpositive",
                    "Interpolated annualized volatility must be strictly positive.");
            return new SingleSliceEvaluation(
                expiry, futures, yearFraction, targetK, sigma, w,
                VolStrikeInterpolationPolicies.TotalVarianceLinear, false, [lower.Strike, upper.Strike], minK, maxK);
        }

        var residuals = new LatticeDecimal[nodes.Length];
        for (var i = 0; i < nodes.Length; i++)
        {
            var hat = model.Evaluate(expiry.Parameters!, nodes[i].LogMoneyness, yearFraction);
            residuals[i] = nodes[i].Volatility - hat;
        }
        var moments = SolveNaturalCubicSplineMoments(nodes, residuals);
        var splineResidual = EvaluateNaturalCubicSpline(nodes, residuals, moments, idx, targetK);
        var smooth = model.Evaluate(expiry.Parameters!, targetK, yearFraction);
        var splineSigma = smooth + splineResidual;
        if (splineSigma.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Residual cubic spline evaluated to a non-positive volatility at the target strike.");
        var splineW = splineSigma * splineSigma * yearFraction;
        if (splineW.CompareTo(Zero) <= 0)
            throw new MarketDataException("vol_surface_coord_nonpositive",
                "Residual cubic spline evaluated to a non-positive total implied variance at the target strike.");
        return new SingleSliceEvaluation(
            expiry, futures, yearFraction, targetK, splineSigma, splineW,
            VolStrikeInterpolationPolicies.ResidualCubicSpline, false, [lower.Strike, upper.Strike], minK, maxK);
    }

    private static SingleSliceEvaluation ExtrapolateStrike(
        IVolModel model,
        SurfaceExpiry expiry,
        LatticeDecimal futures,
        LatticeDecimal yearFraction,
        LatticeDecimal targetK,
        OtmNode edge,
        string strikePolicy,
        string extrapPolicy,
        LatticeDecimal minK,
        LatticeDecimal maxK)
    {
        if (extrapPolicy == VolStrikeExtrapolationPolicies.Refuse)
            throw new MarketDataException("vol_surface_strike_extrapolation_refused",
                "The target strike lies outside the listed out-of-the-money anchor range and strike extrapolation is set to refuse.");

        if (extrapPolicy == VolStrikeExtrapolationPolicies.FlatVariance)
        {
            return new SingleSliceEvaluation(
                expiry, futures, yearFraction, targetK, edge.Volatility, edge.TotalVariance,
                ExtrapolatedFlatVarianceMode, true, [edge.Strike], minK, maxK);
        }

        if (extrapPolicy == VolStrikeExtrapolationPolicies.ModelContinuation)
        {
            RequireFittedSlice(model, expiry);
            var hatTarget = model.Evaluate(expiry.Parameters!, targetK, yearFraction);
            var hatEdge = model.Evaluate(expiry.Parameters!, edge.LogMoneyness, yearFraction);
            if (hatTarget.CompareTo(Zero) <= 0 || hatEdge.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_surface_coord_nonpositive",
                    "Smooth model continuation evaluated to a non-positive volatility at the extrapolated strike.");

            LatticeDecimal sigma;
            LatticeDecimal w;
            if (strikePolicy == VolStrikeInterpolationPolicies.ResidualCubicSpline)
            {
                // Preserve exact C^0 continuity with the outermost anchor node while inheriting the smooth model's wing slope.
                sigma = hatTarget + (edge.Volatility - hatEdge);
                if (sigma.CompareTo(Zero) <= 0)
                    throw new MarketDataException("vol_surface_coord_nonpositive",
                        "Model-continuation wing extrapolation produced a non-positive volatility.");
                w = sigma * sigma * yearFraction;
                if (w.CompareTo(Zero) <= 0)
                    throw new MarketDataException("vol_surface_coord_nonpositive",
                        "Model-continuation wing extrapolation produced a non-positive total implied variance.");
            }
            else
            {
                // Variance-additive continuation uses model total variance directly to avoid an extra Sqrt/square rounding step.
                var wHatTarget = model.EvaluateTotalVariance(expiry.Parameters!, targetK, yearFraction);
                var wHatEdge = model.EvaluateTotalVariance(expiry.Parameters!, edge.LogMoneyness, yearFraction);
                w = edge.TotalVariance + (wHatTarget - wHatEdge);
                if (w.CompareTo(Zero) <= 0)
                    throw new MarketDataException("vol_surface_coord_nonpositive",
                        "Model-continuation wing extrapolation produced a non-positive total implied variance.");
                sigma = (w / yearFraction).Sqrt();
                if (sigma.CompareTo(Zero) <= 0)
                    throw new MarketDataException("vol_surface_coord_nonpositive",
                        "Model-continuation wing extrapolation produced a non-positive volatility.");
            }
            return new SingleSliceEvaluation(
                expiry, futures, yearFraction, targetK, sigma, w,
                ExtrapolatedModelContinuationMode, true, [edge.Strike], minK, maxK);
        }

        throw new MarketDataException("vol_surface_definition", "Unsupported strike extrapolation policy.");
    }

    /// <summary>
    /// Extracts solved OTM anchor nodes strictly by D512 Principle 2: Put for K &lt; F, Call for K &gt;= F.
    /// Never averages Call and Put at K == F and never substitutes an ITM series when the OTM series did not solve.
    /// </summary>
    private static ImmutableArray<OtmNode> ExtractOtmAnchorNodes(
        ImmutableArray<SurfaceSeriesResult> allSeries,
        DateTimeOffset expiryUtc,
        string underlyingCode,
        LatticeDecimal futures,
        LatticeDecimal yearFraction)
    {
        var nodes = ImmutableArray.CreateBuilder<OtmNode>();
        var seenStrikes = new HashSet<ExactDecimal>();
        foreach (var row in allSeries)
        {
            var s = row.Series;
            if (s.ExpiryAt.ToUniversalTime() != expiryUtc || s.UnderlyingCode != underlyingCode)
                continue;
            if (s.Outcome != "solved" || s.MarketVolatility is not { } sigma)
                continue;
            if (s.Strike.CompareTo(default) <= 0)
                throw new MarketDataException("vol_surface_stale",
                    "A solved out-of-the-money anchor carries a non-positive strike.");
            var requiredRight = LatticeDecimal.From(s.Strike).CompareTo(futures) < 0 ? OptionRight.Put : OptionRight.Call;
            if (s.Right != requiredRight)
                continue;
            if (sigma.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_surface_stale",
                    "A solved out-of-the-money anchor carries a non-positive market volatility.");
            if (!seenStrikes.Add(s.Strike))
                throw new MarketDataException("vol_surface_stale",
                    "The stored slice contains duplicate solved out-of-the-money anchor strikes.");
            var k = (LatticeDecimal.From(s.Strike) / futures).Ln();
            var w = sigma * sigma * yearFraction;
            if (w.CompareTo(Zero) <= 0)
                throw new MarketDataException("vol_surface_stale",
                    "A solved out-of-the-money anchor total implied variance underflowed to zero.");
            nodes.Add(new OtmNode(s.Strike, k, sigma, w));
        }
        nodes.Sort((a, b) => a.Strike.CompareTo(b.Strike));
        for (var i = 1; i < nodes.Count; i++)
        {
            if (nodes[i].LogMoneyness.CompareTo(nodes[i - 1].LogMoneyness) <= 0)
                throw new MarketDataException("vol_surface_stale",
                    "Out-of-the-money anchor log-moneyness nodes are not strictly increasing.");
        }
        return nodes.ToImmutable();
    }

    private static void RequireFittedSlice(IVolModel model, SurfaceExpiry expiry)
    {
        if (expiry.Status != "fitted" || expiry.Parameters is null)
            throw new MarketDataException("vol_surface_coord_unfitted",
                "The matched expiry slice does not carry a fitted smooth smile.");
        if (!model.HasValidParameters(expiry.Parameters))
            throw new MarketDataException("vol_surface_stale",
                "Stored smile parameters on the slice are incompatible with the surface model.");
    }

    /// <summary>
    /// Solves the strictly diagonally dominant natural cubic spline tridiagonal system for interior second derivatives
    /// M[1..n-2] (with M[0] = M[n-1] = 0) using the Thomas algorithm in pure 30-place LatticeDecimal.
    /// </summary>
    private static LatticeDecimal[] SolveNaturalCubicSplineMoments(ImmutableArray<OtmNode> nodes, LatticeDecimal[] residuals)
    {
        var n = nodes.Length;
        var moments = new LatticeDecimal[n];
        var m = n - 2;
        if (m <= 0) return moments;

        var h = new LatticeDecimal[n - 1];
        for (var i = 0; i < n - 1; i++)
            h[i] = nodes[i + 1].LogMoneyness - nodes[i].LogMoneyness;

        var diag = new LatticeDecimal[m];
        var rhs = new LatticeDecimal[m];
        for (var j = 0; j < m; j++)
        {
            var i = j + 1;
            diag[j] = Two * (h[i - 1] + h[i]);
            var slopeNext = (residuals[i + 1] - residuals[i]) / h[i];
            var slopePrev = (residuals[i] - residuals[i - 1]) / h[i - 1];
            rhs[j] = Six * (slopeNext - slopePrev);
        }

        // Forward sweep (strict diagonal dominance guarantees diag[j] > h[j+1] > 0 at every step).
        for (var j = 1; j < m; j++)
        {
            var factor = h[j] / diag[j - 1];
            diag[j] -= factor * h[j];
            rhs[j] -= factor * rhs[j - 1];
        }

        // Back substitution.
        moments[n - 2] = rhs[m - 1] / diag[m - 1];
        for (var j = m - 2; j >= 0; j--)
            moments[j + 1] = (rhs[j] - h[j + 1] * moments[j + 2]) / diag[j];

        return moments;
    }

    private static LatticeDecimal EvaluateNaturalCubicSpline(
        ImmutableArray<OtmNode> nodes,
        LatticeDecimal[] residuals,
        LatticeDecimal[] moments,
        int i,
        LatticeDecimal k)
    {
        var h = nodes[i + 1].LogMoneyness - nodes[i].LogMoneyness;
        var u = k - nodes[i].LogMoneyness;
        var v = nodes[i + 1].LogMoneyness - k;
        var cubic = (moments[i] * v * v * v + moments[i + 1] * u * u * u) / (Six * h);
        var linearLeft = (residuals[i] / h - moments[i] * h / Six) * v;
        var linearRight = (residuals[i + 1] / h - moments[i + 1] * h / Six) * u;
        return cubic + linearLeft + linearRight;
    }
}
