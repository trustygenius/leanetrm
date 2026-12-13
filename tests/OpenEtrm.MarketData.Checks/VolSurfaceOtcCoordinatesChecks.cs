using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

// D512 Increment 7 (D575): off-anchor / OTC volatility surface coordinates —
// explicit strike interpolation (none, total_variance_linear_v1, residual_cubic_spline_v1),
// explicit strike extrapolation (refuse, flat_variance_v1, model_continuation_v1),
// strictly same-underlying time interpolation (none, total_variance_linear_v1),
// OTM anchor rules (no ATM averaging, no ITM substitution), arbitrage=refuse guardrail,
// and shared-scenario OTC option valuation, per-slice vega decomposition and smooth
// sticky-moneyness gamma convergence without C^0 node corners.
internal static class VolSurfaceOtcCoordinatesChecks
{
    private static readonly OptionNumericalPolicy Black76 = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
    private static readonly IVolModel Svi = VolModels.Require(VolModels.SviRaw);
    private static readonly IVolModel Quad = VolModels.Require(VolModels.QuadraticLogMoneyness);
    private static readonly DateTimeOffset At = new(2026, 10, 16, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SerialExpiry = new(2026, 11, 4, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RegularExpiry = new(2026, 11, 24, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidExpiry = new(2026, 11, 14, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NextMonthExpiry = new(2026, 12, 28, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BetweenMonthsExpiry = new(2026, 12, 10, 18, 30, 0, TimeSpan.Zero);

    private static readonly DefinitionRevision Definitions = new(Guid.Parse("10000000-0000-0000-0000-00000000d572"), Guid.Parse("20000000-0000-0000-0000-00000000d572"));
    private static readonly ReferenceRevision References = new(Guid.Parse("10000000-0000-0000-0000-00000000d572"), Guid.Parse("30000000-0000-0000-0000-00000000d572"));
    private static readonly ReferenceKey Usd = new(References, "usd");
    private static readonly ReferenceKey Mmbtu = new(References, "mmbtu");
    private static readonly ReferenceKey Lot = new(References, "option_lot");
    private static readonly ReferenceKey Product = new(References, "on_eu");
    private static readonly ReferenceKey DecUnderlying = new(References, "ng_z26");
    private static readonly ReferenceKey Quote = new(References, "usd_mmbtu");
    private static readonly PriceUnit PriceUnit = new(Usd, Mmbtu, D("1"));

    internal static void Run()
    {
        Check("definition policy validation enforces explicit strike extrapolation and arbitrage=refuse guardrail while preserving pre-0539 nulls", PolicyValidationMatrix);
        Check("OTM anchor extraction uses Put for K < F and Call for K >= F with zero ATM averaging and zero ITM substitution", OtmAnchorStrictRules);
        Check("total_variance_linear_v1 strike interpolation matches independent w = sigma^2 * T oracle and reproduces exact anchors", TotalVarianceLinearStrikeOracle);
        Check("residual_cubic_spline_v1 matches independent C^2 natural cubic spline matrix oracle, preserves exact nodes and C^1/C^2 continuity", ResidualCubicSplineOracle);
        Check("strike extrapolation policies (refuse, flat_variance_v1, model_continuation_v1) enforce exact edge continuity and positivity", StrikeExtrapolationPolicies);
        Check("same-underlying time interpolation matches exact total-variance oracle and refuses cross-underlying, extrapolation and calendar arbitrage", SameUnderlyingTimeInterpolationAndRefusals);
        Check("refuse-arbitrage guardrail blocks unconfigured, report-only and violated surfaces from pricing off-anchor coordinates", ArbitrageAndPolicyGuardrails);
        Check("shared ConnectedScenario prices off-anchor time-bracketed OTC option with exact slice-additive vegas, SVI parameter vegas and smooth sticky-moneyness gamma", SharedScenarioOtcValuationAndRisk);
        Check("adversarial review regressions: direct+surface layering, time-bracket SmileSlide/P&L, unfitted/1-anchor flat_variance refusal, InputsRevised/YearFraction/ModelId guards, Base PV wing refusal, cross-slice mixed derivatives, and lazy quadratic collinear shifts", AdversarialReviewRegressions);
        Console.WriteLine("Vol surface OTC coordinates checks passed.");
    }

    private static void PolicyValidationMatrix()
    {
        // Pre-0539 quadratic with all new fields null remains valid (zero backfill).
        var pre0536 = VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_legacy", "ON Legacy", "nymex_on", VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, null, null, null, null),
            FuturesOptionTerms.American);
        if (pre0536.StrikeInterpolationPolicy is not null || pre0536.StrikeExtrapolationPolicy is not null || pre0536.TimeInterpolationPolicy is not null)
            throw new Exception("Pre-0539 null coordinate policies must remain null.");

        // Explicit 'none' strike + 'none' time allows report arbitrage on SVI.
        var listedOnly = VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_svi_listed", "ON SVI Listed", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.CoxRossRubinstein,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Report,
                VolStrikeInterpolationPolicies.None, null, VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.American);
        Equal(VolStrikeInterpolationPolicies.None, listedOnly.StrikeInterpolationPolicy!, "strike none");
        Equal(VolTimeInterpolationPolicies.None, listedOnly.TimeInterpolationPolicy!, "time none");

        // Strike interpolation enabled without explicit strike extrapolation -> vol_strike_extrapolation_required.
        Refused("vol_strike_extrapolation_required", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_otc", "ON OTC", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.TotalVarianceLinear, null, VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.European));

        // Strike extrapolation stated when strike interpolation is none or null -> vol_surface_definition.
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_bad_ext", "ON Bad Ext", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.None, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.European));
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_bad_ext2", "ON Bad Ext 2", "nymex_on", VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                null, VolStrikeExtrapolationPolicies.FlatVariance, null),
            FuturesOptionTerms.European));

        // Off-anchor interpolation (strike OR time) with arbitrage=null or arbitrage=report MUST refuse (D512).
        Refused("vol_arbitrage_policy_required", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_otc_noarb", "ON OTC NoArb", "nymex_on", VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, null,
                VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.European));
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_otc_rep", "ON OTC Report", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Report,
                VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.ModelContinuation, VolTimeInterpolationPolicies.TotalVarianceLinear),
            FuturesOptionTerms.European));
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_time_rep", "ON Time Report", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Report,
                VolStrikeInterpolationPolicies.None, null, VolTimeInterpolationPolicies.TotalVarianceLinear),
            FuturesOptionTerms.European));

        // Unknown enum values refuse with vol_surface_definition.
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_bad_s", "Bad", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse, "linear_vol", VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.European));
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_bad_e", "Bad", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse, VolStrikeInterpolationPolicies.TotalVarianceLinear, "linear_wing", VolTimeInterpolationPolicies.None),
            FuturesOptionTerms.European));
        Refused("vol_surface_definition", () => VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_bad_t", "Bad", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse, VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, "flat_time"),
            FuturesOptionTerms.European));

        // Valid full OTC configuration passes.
        var full = VolSurfaceDefinitions.Validate(
            new VolSurfaceDefinitionDraft("on_otc_full", "ON OTC Full", "nymex_on", VolModels.SviRaw, OptionNumericalPolicies.Black76,
                VolTransportWingRules.ModelContinuation, VolArbitragePolicies.Refuse,
                VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.ModelContinuation, VolTimeInterpolationPolicies.TotalVarianceLinear),
            FuturesOptionTerms.European);
        Equal(VolStrikeInterpolationPolicies.ResidualCubicSpline, full.StrikeInterpolationPolicy!, "spline");
        Equal(VolStrikeExtrapolationPolicies.ModelContinuation, full.StrikeExtrapolationPolicy!, "model_continuation");
        Equal(VolTimeInterpolationPolicies.TotalVarianceLinear, full.TimeInterpolationPolicy!, "time linear");
    }

    private static void OtmAnchorStrictRules()
    {
        // Forward F = 3.50; strike K = 3.50 has BOTH Call (0.40) and Put (0.44): MUST pick Call (K >= F), NEVER average to 0.42!
        // Strike K = 3.25 (< F) has Put UNSOLVED and Call SOLVED (0.45): MUST NOT substitute ITM Call!
        var f = L("3.50");
        var t = Years(RegularExpiry);
        var strikes = new[] { D("3.00"), D("3.25"), D("3.50"), D("3.75"), D("4.00"), D("4.25") };
        var series = ImmutableArray.CreateBuilder<SurfaceSeries>();
        foreach (var k in strikes)
        {
            var putVol = k == D("3.25") ? (LatticeDecimal?)null : SviVol(k, f, t, 0.16, 0.20, -0.30, 0.01, 0.25);
            var callVol = k == D("3.50") ? SviVol(k, f, t, 0.16, 0.20, -0.30, 0.01, 0.25) : SviVol(k, f, t, 0.16, 0.20, -0.30, 0.01, 0.25);
            // Make ITM put at K = 3.50 visibly different (+0.04) to catch any averaging bug!
            if (k == D("3.50")) putVol = callVol + L("0.04");
            // Make ITM call at K = 3.25 solved while OTM put is unsolved!
            var putOutcome = putVol is null ? "option_calibration" : "solved";
            var putPrice = putVol is null ? (ExactDecimal?)null : Black76Price(OptionRight.Put, f, k, putVol.Value, t);
            var callPrice = Black76Price(OptionRight.Call, f, k, callVol, t);
            series.Add(new($"p_{k}", OptionRight.Put, k, RegularExpiry, "ng_z26", putPrice, putOutcome, putVol));
            series.Add(new($"c_{k}", OptionRight.Call, k, RegularExpiry, "ng_z26", callPrice, "solved", callVol));
        }
        var expInput = new SurfaceExpiryInput(RegularExpiry, "ng_z26", f) { YearFraction = t, DiscountToExpiry = L("1") };
        var built = VolSurfaces.Build(Svi, [expInput], series.ToImmutable(), D("0.25"), Black76.Id, VolArbitragePolicies.Refuse);
        var bound = WrapBound(built, Svi.Id, Black76.Id,
            VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None);

        // At K = 3.50 (exact ATM = F): MUST equal Call vol (NOT average of Call and Put!).
        var callAtm = series.Single(s => s.Strike == D("3.50") && s.Right == OptionRight.Call).MarketVolatility!.Value;
        var resAtm = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", D("3.50"), RegularExpiry));
        Equal(callAtm, resAtm.Volatility, "K == F uses OTM Call anchor without averaging Put");
        Equal(VolSurfaceCoordinates.ExactOtmAnchorMode, resAtm.StrikeMode, "exact anchor mode");

        // At K = 3.25 (< F where OTM Put failed): MUST interpolate between 3.00 and 3.50 (NOT substitute ITM Call at 3.25!).
        var res325 = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", D("3.25"), RegularExpiry));
        Equal(VolStrikeInterpolationPolicies.TotalVarianceLinear, res325.StrikeMode, "missing OTM Put triggers interpolation instead of ITM Call");
        Equal(2, res325.BracketingStrikes.Length, "two bracketing OTM strikes");
        Equal(D("3.00"), res325.BracketingStrikes[0], "lower bracket 3.00");
        Equal(D("3.50"), res325.BracketingStrikes[1], "upper bracket 3.50");
    }

    private static void TotalVarianceLinearStrikeOracle()
    {
        var bound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.TotalVarianceLinear,
            VolStrikeExtrapolationPolicies.Refuse,
            VolTimeInterpolationPolicies.None,
            addResidualBump: true);

        var expiry = bound.Result.Expiries.Single(e => e.ExpiryAt == RegularExpiry);
        var f = expiry.Futures!.Value;
        var t = expiry.YearFraction!.Value;

        // Exact OTM anchor at K = 3.50 reproduces exact MarketVolatility.
        var anchor350 = bound.Result.Series.Single(s => s.Series.ExpiryAt == RegularExpiry && s.Series.Strike == D("3.50") && s.Series.Right == OptionRight.Call).Series.MarketVolatility!.Value;
        var exactRes = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", D("3.50"), RegularExpiry));
        Equal(anchor350, exactRes.Volatility, "exact anchor reproduction");
        Equal(VolSurfaceCoordinates.ExactOtmAnchorMode, exactRes.StrikeMode, "exact anchor strike mode");

        // Unlisted strike K = 3.37 between 3.25 (Put) and 3.50 (Call): compare against independent double oracle in w = sigma^2 * T!
        var kLow = D("3.25");
        var kHigh = D("3.50");
        var sLow = (double)decimal.Parse(bound.Result.Series.Single(s => s.Series.ExpiryAt == RegularExpiry && s.Series.Strike == kLow && s.Series.Right == OptionRight.Put).Series.MarketVolatility!.Value.ToString());
        var sHigh = (double)decimal.Parse(anchor350.ToString());
        var fd = (double)decimal.Parse(f.ToString());
        var td = (double)decimal.Parse(t.ToString());
        var lmLow = Math.Log(3.25 / fd);
        var lmHigh = Math.Log(3.50 / fd);
        var lmTarget = Math.Log(3.37 / fd);
        var wLow = sLow * sLow * td;
        var wHigh = sHigh * sHigh * td;
        var theta = (lmTarget - lmLow) / (lmHigh - lmLow);
        var expectedW = wLow + theta * (wHigh - wLow);
        var expectedSigma = Math.Sqrt(expectedW / td);

        var res = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry));
        Equal(VolStrikeInterpolationPolicies.TotalVarianceLinear, res.StrikeMode, "total_variance_linear_v1 mode");
        if (res.Extrapolated) throw new Exception("In-range strike must not be marked extrapolated.");
        Equal(D("3.25"), res.BracketingStrikes[0], "lower strike 3.25");
        Equal(D("3.50"), res.BracketingStrikes[1], "upper strike 3.50");
        Near(expectedSigma, ToDouble(res.Volatility), 1e-12, "linear total variance sigma oracle");
        Near(expectedW, ToDouble(res.TotalVariance), 1e-12, "linear total variance w oracle");
    }

    private static void ResidualCubicSplineOracle()
    {
        // Test 1: Zero residuals (exact SVI smile) -> residual_cubic_spline_v1 reproduces sigma_hat(k) identically!
        var zeroResBound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.ResidualCubicSpline,
            VolStrikeExtrapolationPolicies.Refuse,
            VolTimeInterpolationPolicies.None,
            addResidualBump: false);
        var expZero = zeroResBound.Result.Expiries.Single(e => e.ExpiryAt == RegularExpiry);
        var kTest = (LatticeDecimal.From(D("3.37")) / expZero.Futures!.Value).Ln();
        var hatTest = Svi.Evaluate(expZero.Parameters!, kTest, expZero.YearFraction);
        var resZero = VolSurfaceCoordinates.Resolve(zeroResBound, new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry));
        Near(ToDouble(hatTest), ToDouble(resZero.Volatility), 1e-10, "zero-residual spline equals smooth model");

        // Test 2: Non-zero structured residuals -> independent dense Gauss-Jordan natural cubic spline oracle!
        var bumpedBound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.ResidualCubicSpline,
            VolStrikeExtrapolationPolicies.Refuse,
            VolTimeInterpolationPolicies.None,
            addResidualBump: true);
        var exp = bumpedBound.Result.Expiries.Single(e => e.ExpiryAt == RegularExpiry);
        var f = exp.Futures!.Value;
        var otmNodes = bumpedBound.Result.Series
            .Where(s => s.Series.ExpiryAt == RegularExpiry && s.FitPoint && s.Series.MarketVolatility is not null)
            .OrderBy(s => s.Series.Strike)
            .ToArray();

        var xs = otmNodes.Select(n => ToDouble(n.LogMoneyness!.Value)).ToArray();
        var rs = otmNodes.Select(n => ToDouble(n.Series.MarketVolatility!.Value - Svi.Evaluate(exp.Parameters!, n.LogMoneyness!.Value, exp.YearFraction))).ToArray();
        var oracleM = IndependentNaturalSplineMoments(xs, rs);

        // Verify exact node reproduction on every OTM anchor node!
        foreach (var node in otmNodes)
        {
            var atNode = VolSurfaceCoordinates.Resolve(bumpedBound, new SurfaceCoordinateQuery("ng_z26", node.Series.Strike, RegularExpiry));
            Equal(node.Series.MarketVolatility!.Value, atNode.Volatility, $"exact node reproduction at {node.Series.Strike}");
        }

        // Verify off-anchor evaluations across every interval match independent oracle to 1e-12!
        foreach (var probe in new[] { D("2.87"), D("3.12"), D("3.37"), D("3.63"), D("3.88"), D("4.13") })
        {
            var res = VolSurfaceCoordinates.Resolve(bumpedBound, new SurfaceCoordinateQuery("ng_z26", probe, RegularExpiry));
            Equal(VolStrikeInterpolationPolicies.ResidualCubicSpline, res.StrikeMode, "spline strike mode");
            var x = Math.Log((double)decimal.Parse(probe.ToString()) / ToDouble(f));
            var expectedR = EvaluateNaturalSpline(xs, rs, oracleM, x);
            var expectedSigma = ToDouble(Svi.Evaluate(exp.Parameters!, (LatticeDecimal.From(probe) / f).Ln(), exp.YearFraction)) + expectedR;
            Near(expectedSigma, ToDouble(res.Volatility), 1e-12, $"C^2 residual spline oracle at K={probe}");
        }

        // Verify C^1 and C^2 numerical smoothness across an interior knot (K = 3.50): left & right 1st and 2nd derivatives agree!
        var eps = D("0.0005");
        var kKnot = D("3.50");
        var kMinus2 = kKnot - eps - eps;
        var kMinus1 = kKnot - eps;
        var kPlus1 = kKnot + eps;
        var kPlus2 = kKnot + eps + eps;
        double Eval(ExactDecimal k) => ToDouble(VolSurfaceCoordinates.Resolve(bumpedBound, new SurfaceCoordinateQuery("ng_z26", k, RegularExpiry)).Volatility);
        double Lm(ExactDecimal k) => Math.Log((double)decimal.Parse(k.ToString()) / ToDouble(f));
        var d1Left = (Eval(kKnot) - Eval(kMinus1)) / (Lm(kKnot) - Lm(kMinus1));
        var d1Right = (Eval(kPlus1) - Eval(kKnot)) / (Lm(kPlus1) - Lm(kKnot));
        Near(d1Left, d1Right, 1e-3, "C^1 smoothness across interior knot K=3.50");
        var d2Left = ((Eval(kKnot) - Eval(kMinus1)) / (Lm(kKnot) - Lm(kMinus1)) - (Eval(kMinus1) - Eval(kMinus2)) / (Lm(kMinus1) - Lm(kMinus2))) / (0.5 * (Lm(kKnot) - Lm(kMinus2)));
        var d2Right = ((Eval(kPlus2) - Eval(kPlus1)) / (Lm(kPlus2) - Lm(kPlus1)) - (Eval(kPlus1) - Eval(kKnot)) / (Lm(kPlus1) - Lm(kKnot))) / (0.5 * (Lm(kPlus2) - Lm(kKnot)));
        Near(d2Left, d2Right, 5e-2, "C^2 smoothness across interior knot K=3.50");
    }

    private static void StrikeExtrapolationPolicies()
    {
        // Outermost listed strikes on our fixture are 2.75 and 4.25. Probe K = 2.50 (below min) and K = 4.60 (above max).
        var refuseBound = BuildTwoSameUnderlyingCleanSurface(
            Svi, VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None, addResidualBump: true);
        Refused("vol_surface_strike_extrapolation_refused", () =>
            VolSurfaceCoordinates.Resolve(refuseBound, new SurfaceCoordinateQuery("ng_z26", D("2.50"), RegularExpiry)));
        Refused("vol_surface_strike_extrapolation_refused", () =>
            VolSurfaceCoordinates.Resolve(refuseBound, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry)));

        // flat_variance_v1 equals outermost OTM anchor volatility identically!
        var flatBound = BuildTwoSameUnderlyingCleanSurface(
            Svi, VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.FlatVariance, VolTimeInterpolationPolicies.None, addResidualBump: true);
        var lowAnchor = flatBound.Result.Series.Single(s => s.Series.ExpiryAt == RegularExpiry && s.Series.Strike == D("2.75") && s.Series.Right == OptionRight.Put).Series.MarketVolatility!.Value;
        var highAnchor = flatBound.Result.Series.Single(s => s.Series.ExpiryAt == RegularExpiry && s.Series.Strike == D("4.25") && s.Series.Right == OptionRight.Call).Series.MarketVolatility!.Value;
        var flatLow = VolSurfaceCoordinates.Resolve(flatBound, new SurfaceCoordinateQuery("ng_z26", D("2.50"), RegularExpiry));
        var flatHigh = VolSurfaceCoordinates.Resolve(flatBound, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry));
        if (!flatLow.Extrapolated || !flatHigh.Extrapolated) throw new Exception("Out-of-range queries must flag Extrapolated = true.");
        Equal(VolSurfaceCoordinates.ExtrapolatedFlatVarianceMode, flatLow.StrikeMode, "flat variance mode");
        Equal(lowAnchor, flatLow.Volatility, "flat lower wing equals outermost OTM Put vol");
        Equal(highAnchor, flatHigh.Volatility, "flat upper wing equals outermost OTM Call vol");

        // model_continuation_v1 under residual_cubic_spline_v1: sigma(k) = sigma_hat(k) + (sigma_edge - sigma_hat(k_edge)), C^0 continuous at edge!
        var mcSpline = BuildTwoSameUnderlyingCleanSurface(
            Svi, VolStrikeInterpolationPolicies.ResidualCubicSpline, VolStrikeExtrapolationPolicies.ModelContinuation, VolTimeInterpolationPolicies.None, addResidualBump: true);
        var exp = mcSpline.Result.Expiries.Single(e => e.ExpiryAt == RegularExpiry);
        var f = exp.Futures!.Value;
        var kEdge = (LatticeDecimal.From(D("4.25")) / f).Ln();
        var kWing = (LatticeDecimal.From(D("4.60")) / f).Ln();
        var expectedWing = Svi.Evaluate(exp.Parameters!, kWing, exp.YearFraction) + (highAnchor - Svi.Evaluate(exp.Parameters!, kEdge, exp.YearFraction));
        var actualWing = VolSurfaceCoordinates.Resolve(mcSpline, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry));
        if (!actualWing.Extrapolated) throw new Exception("Wing must be flagged extrapolated.");
        Equal(VolSurfaceCoordinates.ExtrapolatedModelContinuationMode, actualWing.StrikeMode, "model continuation mode");
        Near(ToDouble(expectedWing), ToDouble(actualWing.Volatility), 1e-14, "model continuation spline wing matches exact oracle");

        // model_continuation_v1 under total_variance_linear_v1: w(k) = w_edge + (w_hat(k) - w_hat(k_edge))!
        var mcLin = BuildTwoSameUnderlyingCleanSurface(
            Svi, VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.ModelContinuation, VolTimeInterpolationPolicies.None, addResidualBump: true);
        var hatWing = Svi.Evaluate(exp.Parameters!, kWing, exp.YearFraction);
        var hatEdge = Svi.Evaluate(exp.Parameters!, kEdge, exp.YearFraction);
        var t = exp.YearFraction!.Value;
        var expectedLinW = highAnchor * highAnchor * t + (hatWing * hatWing - hatEdge * hatEdge) * t;
        var actualLinWing = VolSurfaceCoordinates.Resolve(mcLin, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry));
        Near(Math.Sqrt(ToDouble(expectedLinW) / ToDouble(t)), ToDouble(actualLinWing.Volatility), 1e-14, "model continuation total-variance wing oracle");
    }

    private static void SameUnderlyingTimeInterpolationAndRefusals()
    {
        var bound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.ResidualCubicSpline,
            VolStrikeExtrapolationPolicies.ModelContinuation,
            VolTimeInterpolationPolicies.TotalVarianceLinear,
            addResidualBump: true);

        // 1. Intermediate expiry MidExpiry (Nov 14) strictly between SerialExpiry (Nov 4) and RegularExpiry (Nov 24), BOTH on ng_z26!
        var k = D("3.37");
        var r1 = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, SerialExpiry));
        var r2 = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, RegularExpiry));
        var rMid = VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, MidExpiry));

        Equal(VolTimeInterpolationPolicies.TotalVarianceLinear, rMid.TimeMode, "time linear mode");
        Equal(2, rMid.BracketingExpiries.Length, "2 same-underlying bracketing expiries");
        Equal(SerialExpiry, rMid.BracketingExpiries[0].ExpiryAt, "first bracket serial");
        Equal(RegularExpiry, rMid.BracketingExpiries[1].ExpiryAt, "second bracket regular");

        var t1 = ToDouble(r1.YearFraction);
        var t2 = ToDouble(r2.YearFraction);
        var tMid = ToDouble(Years(MidExpiry));
        var alpha = (tMid - t1) / (t2 - t1);
        var expectedW = ToDouble(r1.TotalVariance) + alpha * (ToDouble(r2.TotalVariance) - ToDouble(r1.TotalVariance));
        var expectedSigma = Math.Sqrt(expectedW / tMid);
        Near(expectedW, ToDouble(rMid.TotalVariance), 1e-12, "same-underlying time interpolated total variance");
        Near(expectedSigma, ToDouble(rMid.Volatility), 1e-12, "same-underlying time interpolated sigma");

        // 2. Time extrapolation BEFORE SerialExpiry or AFTER RegularExpiry on ng_z26 MUST refuse!
        Refused("vol_surface_time_extrapolation_refused", () =>
            VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, SerialExpiry.AddDays(-5))));
        Refused("vol_surface_time_extrapolation_refused", () =>
            VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, RegularExpiry.AddDays(5))));

        // 3. Cross-underlying time interpolation (BetweenMonthsExpiry between Nov 24 ng_z26 and Dec 28 ng_f27):
        // ng_f27 has only 1 expiry (Dec 28), so requesting Dec 10 on ng_f27 MUST refuse with vol_surface_time_bracket_missing — NEVER borrows ng_z26!
        Refused("vol_surface_time_bracket_missing", () =>
            VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_f27", k, BetweenMonthsExpiry)));

        // 4. Time interpolation policy = none refuses intermediate expiry even when two same-underlying slices exist!
        var timeNone = bound with { TimeInterpolationPolicy = VolTimeInterpolationPolicies.None };
        Refused("vol_surface_time_interpolation_none", () =>
            VolSurfaceCoordinates.Resolve(timeNone, new SurfaceCoordinateQuery("ng_z26", k, MidExpiry)));
        // Exact listed slice still works when timeInterpolationPolicy == none!
        var exactOk = VolSurfaceCoordinates.Resolve(timeNone, new SurfaceCoordinateQuery("ng_z26", k, RegularExpiry));
        Equal(VolSurfaceCoordinates.ExactSliceTimeMode, exactOk.TimeMode, "exact slice ok under time=none");

        // 5. Expired target (ExpiryAt <= ValuationAt) refuses cleanly!
        Refused("vol_surface_coord_expired", () =>
            VolSurfaceCoordinates.Resolve(bound, new SurfaceCoordinateQuery("ng_z26", k, At)));

        // 6. Calendar total variance inversion (w2 < w1 on same underlying): refuses with vol_surface_calendar_arbitrage!
        var invertedSurface = BuildInvertedCalendarSameUnderlyingSurface();
        Refused("vol_surface_calendar_arbitrage", () =>
            VolSurfaceCoordinates.Resolve(invertedSurface, new SurfaceCoordinateQuery("ng_z26", D("3.50"), MidExpiry)));
    }

    private static void ArbitrageAndPolicyGuardrails()
    {
        var clean = BuildTwoSameUnderlyingCleanSurface(
            Svi, VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.None, addResidualBump: false);

        // Unconfigured strike policy -> vol_surface_strike_interpolation_unconfigured.
        Refused("vol_surface_strike_interpolation_unconfigured", () =>
            VolSurfaceCoordinates.Resolve(clean with { StrikeInterpolationPolicy = null, StrikeExtrapolationPolicy = null },
                new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry)));

        // Strike policy 'none' refuses unlisted strike with vol_surface_strike_interpolation_none (but still returns exact OTM anchor!).
        var noneStrike = clean with { StrikeInterpolationPolicy = VolStrikeInterpolationPolicies.None, StrikeExtrapolationPolicy = null };
        Refused("vol_surface_strike_interpolation_none", () =>
            VolSurfaceCoordinates.Resolve(noneStrike, new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry)));
        var exactUnderNone = VolSurfaceCoordinates.Resolve(noneStrike, new SurfaceCoordinateQuery("ng_z26", D("3.50"), RegularExpiry));
        Equal(VolSurfaceCoordinates.ExactOtmAnchorMode, exactUnderNone.StrikeMode, "exact anchor works under strike=none");

        // Report-policy surface cannot price off-anchor coordinates (D512 guardrail: refuse arbitrage required!).
        var reportSurface = clean with { ArbitragePolicy = VolArbitragePolicies.Report };
        Refused("vol_surface_definition", () =>
            VolSurfaceCoordinates.Resolve(reportSurface, new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry)));

        // Violated refuse-policy receipt refuses immediately!
        var forgedClean = clean with
        {
            Result = clean.Result with
            {
                Arbitrage = new SurfaceArbitrageReport(VolArbitragePolicies.Refuse, VolSurfaceArbitrage.ViolationsRefusedStatus, true, true, 1, 1, [])
            }
        };
        Refused("vol_surface_arbitrage_refused", () =>
            VolSurfaceCoordinates.Resolve(forgedClean, new SurfaceCoordinateQuery("ng_z26", D("3.37"), RegularExpiry)));
    }

    private static void SharedScenarioOtcValuationAndRisk()
    {
        // Book an OTC off-anchor option on MidExpiry (Nov 14, K = 3.37 Call — unlisted strike AND intermediate same-underlying expiry!)
        // on the bound Raw SVI surface (total_variance_linear_v1 strike + model_continuation_v1 wing + total_variance_linear_v1 time).
        // Verify:
        //   a. Exact shared-scenario repricing through PricingInputs.Volatility (zero instrument awareness!).
        //   b. Whole-surface parallel absolute & relative vega decomposes cleanly into SerialSlice + RegularSlice per-slice vegas!
        //   c. All 5 Raw SVI model-parameter vegas (a, b, rho, m, sigma) run cleanly on the time-bracketed OTC option!
        //   d. Sticky-moneyness (sticky_moneyness_model_v1) uses smooth fitted models (sigma_hat_1, sigma_hat_2), so
        //      half / nominal / double finite-difference gamma CONVERGES smoothly (zero C^0 node corner divergence!).
        var bound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.TotalVarianceLinear,
            VolStrikeExtrapolationPolicies.ModelContinuation,
            VolTimeInterpolationPolicies.TotalVarianceLinear,
            addResidualBump: true);

        var surfaceId = bound.Source.SurfaceRevisionId;
        var serialSlice = new SurfaceSliceKey(SerialExpiry, "ng_z26");
        var regularSlice = new SurfaceSliceKey(RegularExpiry, "ng_z26");

        ReferenceKey R(string code) => new(References, code);
        var futCurveKey = new CurveKey(Definitions, "ng_fut_settle");
        var optCurveKey = new CurveKey(Definitions, "on_opt_settle");
        var futQuoteDef = new QuoteSpecification(Quote, QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.001"), D("0.001"), D("0"), D("1000"));
        var optQuoteDef = new QuoteSpecification(R("on_quote"), QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.0001"), D("0.0001"), D("0"), D("1000"));

        var futContractKey = new ContractKey(Definitions, Guid.Parse("50000000-0000-0000-0000-00000000d559"));
        var futSeriesKey = new SeriesKey(Definitions, Guid.Parse("51000000-0000-0000-0000-00000000d559"));
        var futObsId = Guid.Parse("52000000-0000-0000-0000-00000000d559");
        var optContractKey = new ContractKey(Definitions, Guid.Parse("53000000-0000-0000-0000-00000000d559"));
        var optSeriesKey = new SeriesKey(Definitions, Guid.Parse("54000000-0000-0000-0000-00000000d559"));
        var optObsId = Guid.Parse("55000000-0000-0000-0000-00000000d559");

        var fBase = D("3.50");
        var otcSpec = new FuturesOptionSeriesSpecification(
            R("otc_on_20261114_c3_37"),
            Product,
            DecUnderlying,
            new FuturesOptionTerms(OptionRight.Call, D("3.37"), MidExpiry, FuturesOptionTerms.European, "exercise_into_future"),
            D("10000"),
            Usd,
            Lot,
            D("0.0001"),
            "synthetic_auto_exercise_v1",
            false,
            null,
            FuturesOptionInstrument.PremiumPaidUpFront);
        var otcInstrument = new FuturesOptionInstrument(otcSpec);

        var futRequest = new CurveRequest(futCurveKey, futContractKey);
        var optRequest = new CurveRequest(optCurveKey, optContractKey);
        var otcQuery = new SurfaceCoordinateQuery("ng_z26", D("3.37"), MidExpiry);
        var otcVolInput = VolSurfaceCoordinates.CreateVolatilityInput(otcInstrument.Id, bound, otcQuery, futRequest);
        var otcCoord = VolSurfaceCoordinates.Resolve(bound, otcQuery, futRequest);
        var basePrice = FuturesOptionModels.UnitPrice(otcSpec.Terms, LatticeDecimal.From(fBase), otcCoord.Volatility, L("1"), At, Black76, CancellationToken.None);

        var from = new DateOnly(2026, 12, 1);
        var to = new DateOnly(2027, 1, 1);
        var curveModel = new CurveModel(Definitions, References,
            [new(Mmbtu, R("gas"), R("energy_basis"), R("mmbtu_unit"), R("energy")),
             new(Lot, R("gas"), R("contract_basis"), R("contract_unit"), R("count"))],
            [futQuoteDef, optQuoteDef],
            [new MarketContract(futContractKey, ContractKind.Future, from, to, RegularExpiry.AddDays(3), DecUnderlying),
             new MarketContract(optContractKey, ContractKind.FutureOption, from, to, MidExpiry, otcSpec.Key)],
            [new Curve(futCurveKey, Quote, R("hub"), R("uniform"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [futContractKey], [], ObservationRole.DailySettlement, R("exchange"), null),
             new Curve(optCurveKey, R("on_quote"), R("hub"), R("uniform"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [optContractKey], [], ObservationRole.DailySettlement, R("exchange"), null)],
            [new FuturesSeriesSpecification(DecUnderlying, Mmbtu, Usd, D("1"), D("0.001"), R("hub"), R("uniform"), from, to, RegularExpiry.AddDays(3), Mmbtu, D("10000"), LotBasis.FixedTotal, At.AddDays(-30), "physical")],
            [],
            [new MarketSeries(futSeriesKey, futContractKey, Quote, null),
             new MarketSeries(optSeriesKey, optContractKey, R("on_quote"), null)]);

        var baseExact = basePrice.ToExact();
        var optSettle = ExactDecimal.FromScaled((baseExact.ScaledValue / 100_000_000_000_000L) * 100_000_000_000_000L);
        var snapshot = new MarketSnapshot(Guid.Parse("56000000-0000-0000-0000-00000000d559"), Definitions, At, At,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [new SelectedObservation(new InputKey(futSeriesKey, InputUse.Variable),
                new MarketObservation(new ObservationKey(Definitions.CatalogId, futObsId), futSeriesKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, fBase)),
             new SelectedObservation(new InputKey(optSeriesKey, InputUse.Variable),
                new MarketObservation(new ObservationKey(Definitions.CatalogId, optObsId), optSeriesKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, optSettle))])
            .WithKnowledge(Guid.Parse("57000000-0000-0000-0000-00000000d559"), At);

        var basis = curveModel.Build(snapshot, [futRequest, optRequest]);
        var discount = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var otcBinding = new FuturesOptionMarketBinding(
            otcInstrument.Id,
            otcInstrument,
            futRequest,
            optRequest,
            FuturesOptionPricing.DailySettlement,
            new SurfaceAnchorVolatility(otcCoord.Volatility, bound.Source) { Transport = otcVolInput.Transport },
            LatticeDecimal.From(fBase),
            basePrice,
            L("1"),
            Black76,
            snapshot.Id)
        {
            Discounting = discount,
            Surface = bound.Source,
        };

        var bookId = Guid.Parse("60000000-0000-0000-0000-00000000d559");
        var tradeId = Guid.Parse("61000000-0000-0000-0000-00000000d559");
        var bindId = Guid.Parse("62000000-0000-0000-0000-00000000d559");
        var trade = new Trade(tradeId, bookId, [new TradeInstrument(bindId, otcInstrument, new Quantity(D("1"), Lot))]);
        var portfolio = ValuationPortfolio.FromTrades([trade],
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null)
            { OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(otcInstrument.Id, otcBinding) });

        // 1. Sticky-strike whole-surface vs per-slice parallel absolute & relative vegas + 5 SVI parameter vegas!
        var baseStickyStrike = ConnectedScenario.Base(basis.Connected.Scenario.Plan, volatilityDynamics: VolSurfaceDynamics.StickyStrike);
        var preparedStrike = RiskEngine.PrepareConnected(basis.Connected.WithScenario(baseStickyStrike), basis.PricingBindings, [portfolio], basis);

        var absWhole = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var absS1 = absWhole with { Slice = serialSlice };
        var absS2 = absWhole with { Slice = regularSlice };
        var relWhole = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention);
        var relS1 = relWhole with { Slice = serialSlice };
        var relS2 = relWhole with { Slice = regularSlice };
        var sviBumps = new[]
        {
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.005"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = Svi.Id, ModelParameter = "a" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.005"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = Svi.Id, ModelParameter = "b" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = Svi.Id, ModelParameter = "rho" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = Svi.Id, ModelParameter = "m" },
            new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { ModelId = Svi.Id, ModelParameter = "sigma" },
        };

        var riskStrike = RiskEngine.CalculateExact(
            preparedStrike, [],
            [absWhole, absS1, absS2, relWhole, relS1, relS2, .. sviBumps],
            RiskEngine.ExactNumericalPolicy);
        var vf = riskStrike.Groups[0].VolatilityFactors;
        Equal(11, vf.Length, "11 volatility factors");

        var vegaWhole = ToDouble(vf[0].Totals.Single().Values.Sensitivity.Value);
        var vegaS1 = ToDouble(vf[1].Totals.Single().Values.Sensitivity.Value);
        var vegaS2 = ToDouble(vf[2].Totals.Single().Values.Sensitivity.Value);
        if (vegaS1 <= 0 || vegaS2 <= 0) throw new Exception($"Both bracketing slices must carry positive vega on intermediate OTC call: s1={vegaS1}, s2={vegaS2}.");
        // First-order slice additivity: Vega_whole == Vega_slice1 + Vega_slice2 up to O(h^2)!
        Near(vegaWhole, vegaS1 + vegaS2, Math.Abs(vegaWhole) * 5e-3, "whole-surface parallel vega decomposes cleanly into slice 1 + slice 2 vegas");

        var relWholeVal = ToDouble(vf[3].Totals.Single().Values.Sensitivity.Value);
        var relS1Val = ToDouble(vf[4].Totals.Single().Values.Sensitivity.Value);
        var relS2Val = ToDouble(vf[5].Totals.Single().Values.Sensitivity.Value);
        Near(relWholeVal, relS1Val + relS2Val, Math.Abs(relWholeVal) * 5e-3, "whole-surface relative vega decomposes cleanly into slice 1 + slice 2 relative vegas");

        // All 5 SVI parameter vegas must be non-zero (since K = 3.37 != F = 3.50, all 5 SVI parameters move sigma(k)!).
        for (var idx = 6; idx < 11; idx++)
        {
            var val = ToDouble(vf[idx].Totals.Single().Values.Sensitivity.Value);
            if (Math.Abs(val) <= 1e-6)
                throw new Exception($"SVI parameter factor {idx - 6} unexpectedly produced zero sensitivity on off-anchor OTM call.");
        }

        // 2. Sticky-moneyness smooth transport on the time-bracketed OTC option:
        //    Base PV MUST match sticky-strike Base PV identically, while sticky-moneyness delta differs by skew slide,
        //    and half/nominal/double finite-difference gamma converges cleanly (proving ZERO C^0 node corner divergence!).
        var baseStickyMoney = ConnectedScenario.Base(basis.Connected.Scenario.Plan, volatilityDynamics: VolSurfaceDynamics.StickyMoneynessModel);
        var preparedMoney = RiskEngine.PrepareConnected(basis.Connected.WithScenario(baseStickyMoney), basis.PricingBindings, [portfolio], basis);

        var factorTarget = new ContractCurveTarget(futCurveKey, futContractKey);
        var nomBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, factorTarget, PriceUnit, D("0.01"), ConnectedRiskBump.Convention);
        var halfBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, factorTarget, PriceUnit, D("0.005"), ConnectedRiskBump.Convention);
        var dblBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, factorTarget, PriceUnit, D("0.02"), ConnectedRiskBump.Convention);

        var runStrikeF = RiskEngine.CalculateExact(preparedStrike, [nomBump], [], RiskEngine.ExactNumericalPolicy);
        var runMoneyHalf = RiskEngine.CalculateExact(preparedMoney, [halfBump], [], RiskEngine.ExactNumericalPolicy);
        var runMoneyNom = RiskEngine.CalculateExact(preparedMoney, [nomBump], [], RiskEngine.ExactNumericalPolicy);
        var runMoneyDbl = RiskEngine.CalculateExact(preparedMoney, [dblBump], [], RiskEngine.ExactNumericalPolicy);

        Equal(runStrikeF.Groups[0].Factors[0].Totals.Single().Values.Base,
            runMoneyNom.Groups[0].Factors[0].Totals.Single().Values.Base,
            "sticky_moneyness_model_v1 base PV equals sticky_strike_v1 base PV identically");

        var deltaStrike = ToDouble(runStrikeF.Groups[0].Factors[0].Totals.Single().Values.Delta.Value);
        var deltaMoney = ToDouble(runMoneyNom.Groups[0].Factors[0].Totals.Single().Values.Delta.Value);
        if (Math.Abs(deltaMoney - deltaStrike) < 1e-2)
            throw new Exception($"Sticky-moneyness delta ({deltaMoney}) should differ from sticky-strike delta ({deltaStrike}) under negative SVI skew.");

        var gammaHalf = ToDouble(runMoneyHalf.Groups[0].Factors[0].Totals.Single().Values.Gamma.Value);
        var gammaNom = ToDouble(runMoneyNom.Groups[0].Factors[0].Totals.Single().Values.Gamma.Value);
        var gammaDbl = ToDouble(runMoneyDbl.Groups[0].Factors[0].Totals.Single().Values.Gamma.Value);
        Near(gammaNom, gammaHalf, Math.Abs(gammaNom) * 1e-2, "sticky-moneyness half vs nominal gamma converges smoothly");
        Near(gammaNom, gammaDbl, Math.Abs(gammaNom) * 2e-2, "sticky-moneyness double vs nominal gamma converges smoothly");
    }

    private static void AdversarialReviewRegressions()
    {
        var bound = BuildTwoSameUnderlyingCleanSurface(
            Svi,
            VolStrikeInterpolationPolicies.TotalVarianceLinear,
            VolStrikeExtrapolationPolicies.ModelContinuation,
            VolTimeInterpolationPolicies.TotalVarianceLinear,
            addResidualBump: true);
        var surfaceId = bound.Source.SurfaceRevisionId;
        var serialSlice = new SurfaceSliceKey(SerialExpiry, "ng_z26");
        var regularSlice = new SurfaceSliceKey(RegularExpiry, "ng_z26");
        var futCurveKey = new CurveKey(Definitions, "ng_fut_settle");
        var futContractKey = new ContractKey(Definitions, Guid.Parse("50000000-0000-0000-0000-00000000d559"));
        var futRequest = new CurveRequest(futCurveKey, futContractKey);
        var otcQuery = new SurfaceCoordinateQuery("ng_z26", D("3.37"), MidExpiry);
        var otcCoord = VolSurfaceCoordinates.Resolve(bound, otcQuery, futRequest);
        var otcVolInput = VolSurfaceCoordinates.CreateVolatilityInput(Guid.Parse("70000000-0000-0000-0000-00000000d559"), bound, otcQuery, futRequest);

        // A-M4: timeInterpolation=total_variance_linear_v1 without explicit strikeInterpolation refuses with vol_surface_definition.
        Refused("vol_surface_definition", () => VolCoordinatePolicies.Validate(
            VolArbitragePolicies.Refuse, null, null, VolTimeInterpolationPolicies.TotalVarianceLinear));

        // A-H2: SmileSlide and VolatilityMovement work cleanly on time-bracketed OTC coordinates!
        var slideUp = VolSurfaceTransport.SmileSlide(otcCoord.Transport, L("3.65"));
        if (slideUp == L("0")) throw new Exception("Time-bracketed SmileSlide must be non-zero under skewed SVI.");
        var transported = VolSurfaceTransport.TransportVolatility(otcVolInput, L("3.65"));
        Near(ToDouble(otcCoord.Volatility) + ToDouble(slideUp), ToDouble(transported), 1e-12, "time-bracketed SmileSlide matches TransportVolatility");
        var movement = VolSurfaceTransport.VolatilityMovement("otc_axis", otcVolInput, L("0.42"), L("3.65"), VolSurfaceDynamics.StickyMoneynessModel);
        if (movement.UnavailableReason is not null || movement.EffectiveChange is null)
            throw new Exception("Time-bracketed sticky-moneyness P&L VolatilityMovement must succeed.");
        Near(0.42 - ToDouble(transported), double.Parse(movement.EffectiveChange, System.Globalization.CultureInfo.InvariantCulture), 1e-12, "time-bracketed P&L movement matches close - transported");

        // A-H3: Unfitted slice & 1-anchor slice refuse even under flat_variance_v1 wing extrapolation!
        var unfittedSpline = bound with
        {
            StrikeInterpolationPolicy = VolStrikeInterpolationPolicies.ResidualCubicSpline,
            StrikeExtrapolationPolicy = VolStrikeExtrapolationPolicies.FlatVariance,
            Result = bound.Result with
            {
                Expiries = [.. bound.Result.Expiries.Select(e => e.ExpiryAt == RegularExpiry
                    ? e with { Status = "vol_fit_insufficient_strikes", Parameters = null } : e)]
            }
        };
        Refused("vol_surface_coord_unfitted", () =>
            VolSurfaceCoordinates.Resolve(unfittedSpline, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry)));
        var oneAnchorFlat = bound with
        {
            StrikeInterpolationPolicy = VolStrikeInterpolationPolicies.TotalVarianceLinear,
            StrikeExtrapolationPolicy = VolStrikeExtrapolationPolicies.FlatVariance,
            Result = bound.Result with
            {
                Series = [.. bound.Result.Series.Where(s => s.Series.ExpiryAt != RegularExpiry || (s.Series.Strike == D("3.50") && s.Series.Right == OptionRight.Call))]
            }
        };
        Refused("vol_surface_coord_unfitted", () =>
            VolSurfaceCoordinates.Resolve(oneAnchorFlat, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry)));

        // A-H4: InputsRevised, mismatched ModelId, and stale YearFraction vs ValuationAt refuse with vol_surface_stale!
        Refused("vol_surface_stale", () => VolSurfaceCoordinates.Resolve(bound with { InputsRevised = true }, otcQuery));
        Refused("vol_surface_stale", () => VolSurfaceCoordinates.Resolve(
            bound with { Result = bound.Result with { ModelId = Quad.Id } }, otcQuery));
        Refused("vol_surface_stale", () => VolSurfaceCoordinates.Resolve(bound with { ValuationAt = At.AddDays(1) }, otcQuery));

        // A-M1: RequireStickyMoneyness enforces TransportWingRule='refuse' at Base PV on extrapolated OffAnchor strikes!
        var wingRefuseSurface = bound with { TransportWingRule = VolTransportWingRules.Refuse };
        var wingCoord = VolSurfaceCoordinates.Resolve(wingRefuseSurface, new SurfaceCoordinateQuery("ng_z26", D("4.60"), RegularExpiry), futRequest);
        Refused("vol_dynamics_wing_refused", () => VolSurfaceTransport.RequireStickyMoneyness(wingCoord.Transport));

        // A-M2: Combined transport ExpiryStatus reflects unfitted second slice, and RequireModelParameter validates time-bracketed endpoints!
        var (_, _, specA) = VolSurfaceTransport.RequireModelParameter(otcCoord.Transport, "a");
        Equal("a", specA.Name, "time-bracketed RequireModelParameter accepts fitted endpoints");
        var secondUnfitted = bound with
        {
            StrikeInterpolationPolicy = VolStrikeInterpolationPolicies.TotalVarianceLinear,
            StrikeExtrapolationPolicy = VolStrikeExtrapolationPolicies.Refuse,
            Result = bound.Result with
            {
                Expiries = [.. bound.Result.Expiries.Select(e => e.ExpiryAt == RegularExpiry
                    ? e with { Status = "vol_fit_insufficient_strikes", Parameters = null } : e)]
            }
        };
        var mixedCoord = VolSurfaceCoordinates.Resolve(secondUnfitted, otcQuery, futRequest);
        Equal("vol_fit_insufficient_strikes", mixedCoord.Transport.ExpiryStatus, "combined ExpiryStatus reports unfitted second slice");
        Refused("vol_model_param_unfitted", () => VolSurfaceTransport.RequireModelParameter(mixedCoord.Transport, "a"));

        // A-M3: Duplicate same-underlying UTC expiry refuses with vol_surface_slice_ambiguous!
        var dupSlice = bound with
        {
            Result = bound.Result with { Expiries = [.. bound.Result.Expiries, bound.Result.Expiries[0]] }
        };
        Refused("vol_surface_slice_ambiguous", () => VolSurfaceCoordinates.Resolve(dupSlice, otcQuery));

        // A-H1 & A-M6 & A-M5: Build a minimal scenario plan to test direct+surface layering, lazy quadratic collinearity, and cross-slice mixed derivatives!
        ReferenceKey R(string code) => new(References, code);
        var optCurveKey = new CurveKey(Definitions, "on_opt_settle");
        var futQuoteDef = new QuoteSpecification(Quote, QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.001"), D("0.001"), D("0"), D("1000"));
        var optQuoteDef = new QuoteSpecification(R("on_quote"), QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.0001"), D("0.0001"), D("0"), D("1000"));
        var futSeriesKey = new SeriesKey(Definitions, Guid.Parse("51000000-0000-0000-0000-00000000d559"));
        var futObsId = Guid.Parse("52000000-0000-0000-0000-00000000d559");
        var optContractKey = new ContractKey(Definitions, Guid.Parse("53000000-0000-0000-0000-00000000d559"));
        var optSeriesKey = new SeriesKey(Definitions, Guid.Parse("54000000-0000-0000-0000-00000000d559"));
        var optObsId = Guid.Parse("55000000-0000-0000-0000-00000000d559");
        var fBase = D("3.50");
        var otcSpec = new FuturesOptionSeriesSpecification(
            R("otc_on_20261114_c3_37"), Product, DecUnderlying,
            new FuturesOptionTerms(OptionRight.Call, D("3.37"), MidExpiry, FuturesOptionTerms.European, "exercise_into_future"),
            D("10000"), Usd, Lot, D("0.0001"), "synthetic_auto_exercise_v1", false, null, FuturesOptionInstrument.PremiumPaidUpFront);
        var otcInstrument = new FuturesOptionInstrument(otcSpec);
        var optRequest = new CurveRequest(optCurveKey, optContractKey);
        var basePrice = FuturesOptionModels.UnitPrice(otcSpec.Terms, LatticeDecimal.From(fBase), otcCoord.Volatility, L("1"), At, Black76, CancellationToken.None);
        var from = new DateOnly(2026, 12, 1);
        var to = new DateOnly(2027, 1, 1);
        var curveModel = new CurveModel(Definitions, References,
            [new(Mmbtu, R("gas"), R("energy_basis"), R("mmbtu_unit"), R("energy")),
             new(Lot, R("gas"), R("contract_basis"), R("contract_unit"), R("count"))],
            [futQuoteDef, optQuoteDef],
            [new MarketContract(futContractKey, ContractKind.Future, from, to, RegularExpiry.AddDays(3), DecUnderlying),
             new MarketContract(optContractKey, ContractKind.FutureOption, from, to, MidExpiry, otcSpec.Key)],
            [new Curve(futCurveKey, Quote, R("hub"), R("uniform"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [futContractKey], [], ObservationRole.DailySettlement, R("exchange"), null),
             new Curve(optCurveKey, R("on_quote"), R("hub"), R("uniform"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [optContractKey], [], ObservationRole.DailySettlement, R("exchange"), null)],
            [new FuturesSeriesSpecification(DecUnderlying, Mmbtu, Usd, D("1"), D("0.001"), R("hub"), R("uniform"), from, to, RegularExpiry.AddDays(3), Mmbtu, D("10000"), LotBasis.FixedTotal, At.AddDays(-30), "physical")],
            [],
            [new MarketSeries(futSeriesKey, futContractKey, Quote, null),
             new MarketSeries(optSeriesKey, optContractKey, R("on_quote"), null)]);
        var baseExact = basePrice.ToExact();
        var optSettle = ExactDecimal.FromScaled((baseExact.ScaledValue / 100_000_000_000_000L) * 100_000_000_000_000L);
        var snapshot = new MarketSnapshot(Guid.Parse("56000000-0000-0000-0000-00000000d559"), Definitions, At, At,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering,
            [new SelectedObservation(new InputKey(futSeriesKey, InputUse.Variable),
                new MarketObservation(new ObservationKey(Definitions.CatalogId, futObsId), futSeriesKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, fBase)),
             new SelectedObservation(new InputKey(optSeriesKey, InputUse.Variable),
                new MarketObservation(new ObservationKey(Definitions.CatalogId, optObsId), optSeriesKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, optSettle))])
            .WithKnowledge(Guid.Parse("57000000-0000-0000-0000-00000000d559"), At);
        var basis = curveModel.Build(snapshot, [futRequest, optRequest]);

        // A-H1: Direct volatility shift (+0.05) MUST survive a child slice shift (+0.01) on a time-bracketed OTC input!
        var baseScen = ConnectedScenario.Base(basis.Connected.Scenario.Plan, volatilityDynamics: VolSurfaceDynamics.StickyStrike);
        var scenDirect = baseScen.WithLayer([], null, [new VolatilityShift(otcVolInput.Id, D("0.05"), VolatilityShift.ParentAdditive)]);
        var scenDirectPlusSlice = scenDirect.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = serialSlice }]);
        var vBase = ToDouble(baseScen.ApplyVolatility(otcVolInput));
        var vDirect = ToDouble(scenDirect.ApplyVolatility(otcVolInput));
        var vChild = ToDouble(scenDirectPlusSlice.ApplyVolatility(otcVolInput));
        Near(vBase + 0.05, vDirect, 1e-12, "parent direct shift adds +0.05");
        if (vChild <= vDirect)
            throw new Exception($"Child +0.01 slice shift must strictly increase parent direct-shifted vol ({vDirect}), got {vChild}.");

        // A-M6: Pure parallel absolute shift (-0.25) on Quadratic surface with a=0.20 and OTM option vol=0.445 MUST succeed!
        var quadOptVol = new VolatilityInput(Guid.Parse("71000000-0000-0000-0000-00000000d559"), "0.445", VolatilityInput.Annualized)
        {
            SurfaceId = surfaceId,
            Transport = new SurfaceSliceTransport(futRequest, L("3.50"), D("4.97"), Quad.Id, "fitted",
                new SmileParameters(L("0.20"), L("0"), L("2.0")), L("-0.4"), L("0.4"), VolTransportWingRules.ModelContinuation)
            {
                Slice = regularSlice,
                CoordinateKind = SurfaceCoordinateKind.OffAnchor,
            }
        };
        var scenNegQuad = baseScen.WithLayer([], null, [new VolatilityShift(surfaceId, D("-0.25"), VolatilityShift.ParentAdditive) { ParallelSurface = true }]);
        Near(0.195, ToDouble(scenNegQuad.ApplyVolatility(quadOptVol)), 1e-12, "pure parallel negative shift on quadratic surface does not spuriously fail on ATM 'a'");

        // A-M5: Cross-slice mixed derivative (SerialSlice x RegularSlice) on time-bracketed OTC option succeeds via CalculateFiniteDifferences!
        var otcBinding = new FuturesOptionMarketBinding(
            otcInstrument.Id, otcInstrument, futRequest, optRequest, FuturesOptionPricing.DailySettlement,
            new SurfaceAnchorVolatility(otcCoord.Volatility, bound.Source) { Transport = otcVolInput.Transport },
            LatticeDecimal.From(fBase), basePrice, L("1"), Black76, snapshot.Id)
        {
            Discounting = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted),
            Surface = bound.Source,
        };
        var trade = new Trade(Guid.Parse("61000000-0000-0000-0000-00000000d559"), Guid.Parse("60000000-0000-0000-0000-00000000d559"),
            [new TradeInstrument(Guid.Parse("62000000-0000-0000-0000-00000000d559"), otcInstrument, new Quantity(D("1"), Lot))]);
        var portfolio = ValuationPortfolio.FromTrades([trade],
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null)
            { OptionBindings = ImmutableDictionary<Guid, FuturesOptionMarketBinding>.Empty.Add(otcInstrument.Id, otcBinding) });
        var prepared = RiskEngine.PrepareConnected(basis.Connected.WithScenario(baseScen), basis.PricingBindings, [portfolio], basis);
        var tol = new FiniteDifferenceTolerance(D("0.01"), D("0.1"));
        var axisS1 = new ConnectedSensitivityAxis("s1", new ParallelVolatilitySensitivityInput(surfaceId, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention) { Slice = serialSlice }, tol, tol);
        var axisS2 = new ConnectedSensitivityAxis("s2", new ParallelVolatilitySensitivityInput(surfaceId, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention) { Slice = regularSlice }, tol, tol);
        var fd = RiskEngine.CalculateFiniteDifferences(prepared,
            new ConnectedFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [axisS1, axisS2], [new ConnectedMixedSensitivity("s1_x_s2", "s1", "s2", tol)]),
            RiskEngine.ExactNumericalPolicy);
        if (!fd.Derivatives.Any(d => d.Id == "s1_x_s2" && d.Formula == RiskEngine.CentralMixedGamma))
            throw new Exception("Cross-slice mixed derivative must be computed on time-bracketed OTC option.");
        // Overlapping whole-surface vs single-slice MUST still refuse!
        var axisWhole = new ConnectedSensitivityAxis("whole", new ParallelVolatilitySensitivityInput(surfaceId, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention), tol, tol);
        Refused("risk_sensitivity", () => RiskEngine.CalculateFiniteDifferences(prepared,
            new ConnectedFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [axisWhole, axisS1], [new ConnectedMixedSensitivity("whole_x_s1", "whole", "s1", tol)]),
            RiskEngine.ExactNumericalPolicy));
    }

    // ---- Independent helpers & fixture builders ----

    private static BoundVolSurface BuildTwoSameUnderlyingCleanSurface(
        IVolModel model,
        string? strikeInterp,
        string? strikeExtrap,
        string? timeInterp,
        bool addResidualBump)
    {
        var f1 = L("3.50");
        var fNext = L("3.60");
        var tSerial = Years(SerialExpiry);
        var tRegular = Years(RegularExpiry);
        var tNext = Years(NextMonthExpiry);
        var strikes = new[] { D("2.75"), D("3.00"), D("3.25"), D("3.50"), D("3.75"), D("4.00"), D("4.25") };
        var residualDeltas = new[] { 0.0, 0.0020, -0.0015, 0.0018, -0.0012, 0.0014, 0.0 };

        var series = ImmutableArray.CreateBuilder<SurfaceSeries>();
        void AddSlice(DateTimeOffset exp, string underlying, LatticeDecimal f, LatticeDecimal t, double aRate, double bRate)
        {
            for (var i = 0; i < strikes.Length; i++)
            {
                var k = strikes[i];
                var baseVol = SviVol(k, f, t, aRate, bRate, -0.30, 0.01, 0.25);
                var vol = addResidualBump ? baseVol + L(residualDeltas[i].ToString("F6", System.Globalization.CultureInfo.InvariantCulture)) : baseVol;
                var callP = Black76Price(OptionRight.Call, f, k, vol, t);
                var putP = Black76Price(OptionRight.Put, f, k, vol, t);
                series.Add(new($"{underlying}_{exp:MMdd}_c{k}", OptionRight.Call, k, exp, underlying, callP, "solved", vol));
                series.Add(new($"{underlying}_{exp:MMdd}_p{k}", OptionRight.Put, k, exp, underlying, putP, "solved", vol));
            }
        }

        // Serial (19d) and Regular (39d) share underlying ng_z26 with strictly increasing total variance (w_regular > w_serial)!
        AddSlice(SerialExpiry, "ng_z26", f1, tSerial, 0.14, 0.18);
        AddSlice(RegularExpiry, "ng_z26", f1, tRegular, 0.16, 0.20);
        // Next month (73d) has DIFFERENT underlying ng_f27 (lower seasonal vol is NOT calendar arbitrage).
        AddSlice(NextMonthExpiry, "ng_f27", fNext, tNext, 0.12, 0.16);

        var inputs = ImmutableArray.Create(
            new SurfaceExpiryInput(SerialExpiry, "ng_z26", f1) { YearFraction = tSerial, DiscountToExpiry = L("1") },
            new SurfaceExpiryInput(RegularExpiry, "ng_z26", f1) { YearFraction = tRegular, DiscountToExpiry = L("1") },
            new SurfaceExpiryInput(NextMonthExpiry, "ng_f27", fNext) { YearFraction = tNext, DiscountToExpiry = L("1") });

        var built = VolSurfaces.Build(model, inputs, series.ToImmutable(), D("0.25"), Black76.Id, VolArbitragePolicies.Refuse);
        if (built.Arbitrage?.Status != VolSurfaceArbitrage.CleanStatus)
            throw new Exception($"Expected clean synthetic OTC test surface, got {built.Arbitrage?.Status}: {string.Join("; ", built.Arbitrage?.Violations.Select(v => v.Detail) ?? [])}");
        return WrapBound(built, model.Id, Black76.Id, strikeInterp, strikeExtrap, timeInterp);
    }

    private static BoundVolSurface BuildInvertedCalendarSameUnderlyingSurface()
    {
        // Craft a surface where SerialExpiry has higher total variance than RegularExpiry on the same underlying ng_z26,
        // with a clean arbitrage receipt stamped so Resolve's runtime calendar monotonicity guard is tested directly!
        var f = L("3.50");
        var tSerial = Years(SerialExpiry);
        var tRegular = Years(RegularExpiry);
        var strikes = new[] { D("3.00"), D("3.25"), D("3.50"), D("3.75"), D("4.00") };
        var series = ImmutableArray.CreateBuilder<SurfaceSeries>();
        foreach (var (exp, t, vol) in new[] { (SerialExpiry, tSerial, L("0.80")), (RegularExpiry, tRegular, L("0.20")) })
        {
            foreach (var k in strikes)
            {
                series.Add(new($"c_{exp:MMdd}_{k}", OptionRight.Call, k, exp, "ng_z26", Black76Price(OptionRight.Call, f, k, vol, t), "solved", vol));
                series.Add(new($"p_{exp:MMdd}_{k}", OptionRight.Put, k, exp, "ng_z26", Black76Price(OptionRight.Put, f, k, vol, t), "solved", vol));
            }
        }
        var inputs = ImmutableArray.Create(
            new SurfaceExpiryInput(SerialExpiry, "ng_z26", f) { YearFraction = tSerial, DiscountToExpiry = L("1") },
            new SurfaceExpiryInput(RegularExpiry, "ng_z26", f) { YearFraction = tRegular, DiscountToExpiry = L("1") });
        var built = VolSurfaces.Build(Quad, inputs, series.ToImmutable(), D("0.25"), Black76.Id, null) with
        {
            Arbitrage = new SurfaceArbitrageReport(VolArbitragePolicies.Refuse, VolSurfaceArbitrage.CleanStatus, true, true, 1, 0, [])
        };
        return WrapBound(built, Quad.Id, Black76.Id,
            VolStrikeInterpolationPolicies.TotalVarianceLinear, VolStrikeExtrapolationPolicies.Refuse, VolTimeInterpolationPolicies.TotalVarianceLinear);
    }

    private static BoundVolSurface WrapBound(
        VolSurfaceResult result,
        string modelId,
        string solverPolicy,
        string? strikeInterp,
        string? strikeExtrap,
        string? timeInterp) =>
        new(
            new VolSurfaceAnchorRef(
                Guid.Parse("80000000-0000-0000-0000-00000000d559"),
                Guid.Parse("90000000-0000-0000-0000-00000000d559"),
                1,
                Guid.Parse("a0000000-0000-0000-0000-00000000d559")),
            "on_eu",
            modelId,
            solverPolicy,
            At,
            result,
            ImmutableHashSet<Guid>.Empty,
            false)
        {
            TransportWingRule = VolTransportWingRules.ModelContinuation,
            ArbitragePolicy = VolArbitragePolicies.Refuse,
            StrikeInterpolationPolicy = strikeInterp,
            StrikeExtrapolationPolicy = strikeExtrap,
            TimeInterpolationPolicy = timeInterp,
        };

    private static LatticeDecimal Years(DateTimeOffset expiry) =>
        LatticeDecimal.Parse(((expiry - At).Ticks).ToString(System.Globalization.CultureInfo.InvariantCulture)) /
        LatticeDecimal.Parse((365L * TimeSpan.TicksPerDay).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static LatticeDecimal SviVol(ExactDecimal strike, LatticeDecimal f, LatticeDecimal t, double aRate, double bRate, double rho, double m, double sigma)
    {
        var td = ToDouble(t);
        var k = Math.Log((double)decimal.Parse(strike.ToString()) / ToDouble(f));
        var w = aRate * td + bRate * td * (rho * (k - m) + Math.Sqrt((k - m) * (k - m) + sigma * sigma));
        return LatticeDecimal.Parse(Math.Sqrt(w / td).ToString("G17", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static ExactDecimal Black76Price(OptionRight right, LatticeDecimal f, ExactDecimal strike, LatticeDecimal vol, LatticeDecimal t)
    {
        var fd = ToDouble(f);
        var kd = (double)decimal.Parse(strike.ToString());
        var vd = ToDouble(vol);
        var td = ToDouble(t);
        var s = vd * Math.Sqrt(td);
        var d1 = (Math.Log(fd / kd) + 0.5 * s * s) / s;
        var d2 = d1 - s;
        static double Cdf(double x) => 0.5 * (1.0 + Erf(x / Math.Sqrt(2.0)));
        var p = right == OptionRight.Call ? fd * Cdf(d1) - kd * Cdf(d2) : kd * Cdf(-d2) - fd * Cdf(-d1);
        return ExactDecimal.Parse(Math.Round(p, 6).ToString("F6", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static double Erf(double x)
    {
        var sign = x < 0 ? -1.0 : 1.0;
        x = Math.Abs(x);
        var t = 1.0 / (1.0 + 0.3275911 * x);
        var y = 1.0 - (((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t) * Math.Exp(-x * x);
        return sign * y;
    }

    // Independent dense Gaussian-elimination natural cubic spline oracle (no shared code with implementation).
    private static double[] IndependentNaturalSplineMoments(double[] x, double[] y)
    {
        var n = x.Length;
        var m = n - 2;
        var a = new double[m, m + 1];
        for (var i = 1; i <= m; i++)
        {
            var hPrev = x[i] - x[i - 1];
            var hNext = x[i + 1] - x[i];
            var row = i - 1;
            if (row > 0) a[row, row - 1] = hPrev;
            a[row, row] = 2.0 * (hPrev + hNext);
            if (row + 1 < m) a[row, row + 1] = hNext;
            a[row, m] = 6.0 * ((y[i + 1] - y[i]) / hNext - (y[i] - y[i - 1]) / hPrev);
        }
        for (var col = 0; col < m; col++)
        {
            var piv = a[col, col];
            for (var c = col; c <= m; c++) a[col, c] /= piv;
            for (var r = 0; r < m; r++)
            {
                if (r == col) continue;
                var f = a[r, col];
                for (var c = col; c <= m; c++) a[r, c] -= f * a[col, c];
            }
        }
        var moments = new double[n];
        for (var i = 1; i <= m; i++) moments[i] = a[i - 1, m];
        return moments;
    }

    private static double EvaluateNaturalSpline(double[] x, double[] y, double[] m, double target)
    {
        var idx = 0;
        while (idx + 1 < x.Length - 1 && target > x[idx + 1]) idx++;
        var h = x[idx + 1] - x[idx];
        var u = target - x[idx];
        var v = x[idx + 1] - target;
        return (m[idx] * v * v * v + m[idx + 1] * u * u * u) / (6.0 * h)
             + (y[idx] / h - m[idx] * h / 6.0) * v
             + (y[idx + 1] / h - m[idx + 1] * h / 6.0) * u;
    }

    private static ExactDecimal D(string s) => ExactDecimal.Parse(s);
    private static LatticeDecimal L(string s) => LatticeDecimal.Parse(s);
    private static double ToDouble(LatticeDecimal v) => double.Parse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture);
    private static double ToDouble(SignedRatio r) => double.Parse(r.Format(18, MidpointRounding.ToEven), System.Globalization.CultureInfo.InvariantCulture);
    private static double ToDouble(ExactMoney m) =>
        ToDouble(new SignedRatio(System.Numerics.BigInteger.Parse(m.Numerator, System.Globalization.CultureInfo.InvariantCulture),
            System.Numerics.BigInteger.Parse(m.Denominator, System.Globalization.CultureInfo.InvariantCulture)));

    private static void Check(string name, Action body)
    {
        body();
        Console.WriteLine("PASS " + name);
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected '{expected}', got '{actual}'.");
    }

    private static void Near(double expected, double actual, double tolerance, string label)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new Exception($"{label}: expected {expected:G17} ± {tolerance:G6}, got {actual:G17} (diff {Math.Abs(expected - actual):G6}).");
    }

    private static void Refused(string code, Action body)
    {
        try
        {
            body();
        }
        catch (MarketDataException error) when (error.Code == code)
        {
            return;
        }
        catch (MarketDataException error)
        {
            throw new Exception($"Expected MarketDataException('{code}'), got '{error.Code}': {error.Message}");
        }
        throw new Exception($"Expected MarketDataException('{code}'), but succeeded.");
    }
}
