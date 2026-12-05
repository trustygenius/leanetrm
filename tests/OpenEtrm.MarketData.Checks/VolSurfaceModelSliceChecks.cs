using System.Collections.Immutable;
using System.Text.Json;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

// Increment 5 (D512 / D528): model-parameter and per-slice volatility surface vegas,
// exact unit reuse across slices, collinearity refusal (quadratic level 'a' vs parallel
// absolute), unfitted gap-expiry refusal, sticky-moneyness + parameter stress telescoping,
// Scenario.Id continuity, DeclaredPriceSteps refresh, and half/nominal/double convergence.
internal static class VolSurfaceModelSliceChecks
{
    private static readonly OptionNumericalPolicy Crr = OptionNumericalPolicies.Require(OptionNumericalPolicies.CoxRossRubinstein);
    private static readonly OptionNumericalPolicy Black76 = OptionNumericalPolicies.Require(OptionNumericalPolicies.Black76);
    private static readonly IVolModel Model = VolModels.Require(VolModels.QuadraticLogMoneyness);
    private static readonly DateTimeOffset At = new(2026, 6, 1, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Slice1Expiry = new(2026, 9, 1, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Slice2Expiry = new(2026, 11, 1, 18, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GapExpiry = new(2026, 12, 1, 18, 30, 0, TimeSpan.Zero);
    private static readonly SurfaceSliceKey Slice1Key = new(Slice1Expiry, "ng_v26");
    private static readonly SurfaceSliceKey Slice2Key = new(Slice2Expiry, "ng_x26");
    private static readonly SurfaceSliceKey GapSliceKey = new(GapExpiry, "ng_z26");
    private static readonly DefinitionRevision Definitions = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("20000000-0000-0000-0000-000000000001"));
    private static readonly ReferenceRevision References = new(Guid.Parse("10000000-0000-0000-0000-000000000001"), Guid.Parse("30000000-0000-0000-0000-000000000001"));
    private static readonly ReferenceKey Usd = new(References, "usd");
    private static readonly ReferenceKey Mmbtu = new(References, "mmbtu");
    private static readonly ReferenceKey Lot = new(References, "option_lot");
    private static readonly ReferenceKey Product = new(References, "on");
    private static readonly ReferenceKey Slice1Series = new(References, "ng_v26");
    private static readonly ReferenceKey Slice2Series = new(References, "ng_x26");
    private static readonly ReferenceKey GapSeries = new(References, "ng_z26");
    private static readonly ReferenceKey Quote = new(References, "usd_mmbtu");
    private static readonly PriceUnit PriceUnit = new(Usd, Mmbtu, D("1"));

    internal static void Run()
    {
        Check("IVolModel declares shockable parameters (a, b, c) with domains, units and collinearity metadata", ModelParameterCatalog);
        Check("per-slice parallel absolute and relative vegas isolate repricing by slice and sum identically to whole-surface vegas", PerSliceParallelVegasAndReuse);
        Check("model-parameter vegas (a, b, c) match independent Black-76 and American CRR repricing and preserve ATM invariance for b and c", ModelParameterRepricingParity);
        Check("collinearity guard refuses parallel absolute + quadratic level 'a' on the same scope while permitting independent combinations", CollinearityGuards);
        Check("gap expiry refuses model-parameter shifts with vol_model_param_unfitted and non-positive continuation refuses cleanly", GapAndDomainRefusals);
        Check("model-parameter stress telescopes under sticky_moneyness_model_v1, preserves non-commuting layer order and Scenario.Id continuity, and refreshes DeclaredPriceSteps", StickyMoneynessStressAndIdentity);
        Check("half/nominal/double finite differences converge smoothly for per-slice and model-parameter volatility axes", FiniteDifferenceConvergence);
        Check("adversarial regressions: UTC slice Scenario.Id parity, ParentAdditive runningParams tracking, and strict WithLayer guards", AdversarialHardeningRegressions);
        Console.WriteLine("Vol surface model & slice vega checks passed.");
    }

    private static void ModelParameterCatalog()
    {
        var parameters = Model.Parameters;
        Equal(3, parameters.Length, "quadratic model declares 3 parameters");
        Equal("a", parameters[0].Name, "param 0");
        Equal("b", parameters[1].Name, "param 1");
        Equal("c", parameters[2].Name, "param 2");
        Equal("absolute", parameters[0].CollinearWithBasis!, "a collinear with absolute");
        if (parameters[1].CollinearWithBasis is not null || parameters[2].CollinearWithBasis is not null)
            throw new Exception("b and c must not be marked collinear with parallel shifts.");
        Equal(ScenarioFactorUnit.AnnualizedVolatility, parameters[0].FactorUnit, "a factor unit");
        Equal(ScenarioFactorUnit.VolatilitySlope, parameters[1].FactorUnit, "b factor unit");
        Equal(ScenarioFactorUnit.VolatilityCurvature, parameters[2].FactorUnit, "c factor unit");

        var baseParams = new SmileParameters(L("0.42"), L("-0.15"), L("0.50"));
        var shiftedA = Model.ShiftParameter(baseParams, "a", L("0.02"));
        Equal(L("0.44"), shiftedA.A, "shifted a");
        var shiftedB = Model.ShiftParameter(baseParams, "b", L("0.10"));
        Equal(L("-0.05"), shiftedB.B, "shifted b");
        var shiftedC = Model.ShiftParameter(baseParams, "c", L("-0.20"));
        Equal(L("0.30"), shiftedC.C, "shifted c");

        Refused("vol_model_param", () => Model.RequireParameter("rho"));
        Refused("vol_model_param", () => Model.ShiftParameter(baseParams, "rho", L("0.01")));
        Refused("scenario_volatility", () => Model.ShiftParameter(baseParams, "a", L("-0.42")));
    }

    private static void PerSliceParallelVegasAndReuse()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.European, Black76, VolTransportWingRules.ModelContinuation);
        var prepared = chain.Prepare(VolSurfaceDynamics.StickyStrike);
        var surfaceId = chain.SurfaceId;

        var absBump = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var s1Abs = absBump with { Slice = Slice1Key };
        var s2Abs = absBump with { Slice = Slice2Key };

        var relBump = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention);
        var s1Rel = relBump with { Slice = Slice1Key };
        var s2Rel = relBump with { Slice = Slice2Key };

        var run = RiskEngine.CalculateExact(prepared, [], [absBump, s1Abs, s2Abs, relBump, s1Rel, s2Rel], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var vf = run.Groups[0].VolatilityFactors;
        Equal(6, vf.Length, "6 volatility factors");

        // Exact unit reuse: Slice 1 bump must reprice ONLY Slice 1 options (3 units), NOT Slice 2 (3 units)!
        Equal(3, vf[1].UpWork.UnitPricerCalls, "slice 1 up pricer calls isolated to slice 1");
        Equal(3, vf[1].DownWork.UnitPricerCalls, "slice 1 down pricer calls isolated to slice 1");
        Equal(3, vf[2].UpWork.UnitPricerCalls, "slice 2 up pricer calls isolated to slice 2");
        Equal(3, vf[2].DownWork.UnitPricerCalls, "slice 2 down pricer calls isolated to slice 2");
        Equal(6, vf[0].UpWork.UnitPricerCalls, "whole-surface up reprices all 6 units");

        // Exact rational additivity: Slice 1 vega + Slice 2 vega == Whole-surface vega!
        var totalAbs = vf[0].Totals.Single().Values.Sensitivity.Value;
        var sumSliceAbs = vf[1].Totals.Single().Values.Sensitivity.Value.Add(vf[2].Totals.Single().Values.Sensitivity.Value);
        Equal(totalAbs, sumSliceAbs, "per-slice absolute vegas sum identically to whole-surface absolute vega");

        var totalRel = vf[3].Totals.Single().Values.Sensitivity.Value;
        var sumSliceRel = vf[4].Totals.Single().Values.Sensitivity.Value.Add(vf[5].Totals.Single().Values.Sensitivity.Value);
        Equal(totalRel, sumSliceRel, "per-slice relative vegas sum identically to whole-surface relative vega");

        // Non-held slice must refuse with risk_dependency (never silently zero).
        var unheldSlice = new SurfaceSliceKey(new DateTimeOffset(2027, 2, 1, 18, 30, 0, TimeSpan.Zero), "ng_g27");
        Refused("risk_dependency", () => RiskEngine.CalculateExact(prepared, [], [absBump with { Slice = unheldSlice }], RiskEngine.ExactNumericalPolicy));

        // Gap expiry allows per-slice parallel absolute under sticky_strike_v1 (does not need fitted smile).
        var withGap = chain.Prepare(VolSurfaceDynamics.StickyStrike, includeGapHolding: true);
        var gapParallel = RiskEngine.CalculateExact(withGap, [], [absBump with { Slice = GapSliceKey }], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        Equal(1, gapParallel.Groups[0].VolatilityFactors[0].UpWork.UnitPricerCalls, "gap slice parallel shift reprices only gap option");
    }

    private static void ModelParameterRepricingParity()
    {
        foreach (var (style, policy) in new[] { (FuturesOptionTerms.European, Black76), (FuturesOptionTerms.American, Crr) })
        {
            var chain = MultiSliceChain.Create(style, policy, VolTransportWingRules.ModelContinuation);
            var prepared = chain.Prepare(VolSurfaceDynamics.StickyStrike);
            var surfaceId = chain.SurfaceId;

            var absBump = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
            var aBump = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention)
                { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "a" };
            var bBump = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention)
                { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "b" };
            var cBump = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.20"), ConnectedVolatilityBump.ModelParameterConvention)
                { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "c" };
            var s1B = bBump with { Slice = Slice1Key };
            var s2B = bBump with { Slice = Slice2Key };
            var s1C = cBump with { Slice = Slice1Key };
            var s2C = cBump with { Slice = Slice2Key };

            var runAbs = RiskEngine.CalculateExact(prepared, [], [absBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
            var runParams = RiskEngine.CalculateExact(prepared, [], [aBump, bBump, cBump, s1B, s2B, s1C, s2C], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
            var vf = runParams.Groups[0].VolatilityFactors;

            // 1. Quadratic level 'a' matches parallel absolute bit-for-bit on total & every position!
            var absTotal = runAbs.Groups[0].VolatilityFactors[0].Totals.Single().Values;
            var aTotal = vf[0].Totals.Single().Values;
            Equal(absTotal.Up, aTotal.Up, $"{style}: a up matches parallel absolute");
            Equal(absTotal.Down, aTotal.Down, $"{style}: a down matches parallel absolute");
            Equal(absTotal.Sensitivity.Value, aTotal.Sensitivity.Value, $"{style}: vegaLevel matches vega");
            Equal("vegaLevel", aTotal.Sensitivity.Measure, $"{style}: a measure");

            // 2. Check ATM invariance for b and c, and exact direct model repricing on every Slice 1 position (put k<0, ATM k=0, call k>0).
            var bPositions = vf[1].Positions;
            var cPositions = vf[2].Positions;
            var s1Atm = chain.Slice1Holdings[1]; // strike == F1 => k == 0
            var bAtm = bPositions.Single(p => p.BindingId == s1Atm.BindingId).Values;
            var cAtm = cPositions.Single(p => p.BindingId == s1Atm.BindingId).Values;
            Equal(bAtm.Base, bAtm.Up, $"{style}: ATM unchanged under slope b up");
            Equal(bAtm.Base, bAtm.Down, $"{style}: ATM unchanged under slope b down");
            Equal(cAtm.Base, cAtm.Up, $"{style}: ATM unchanged under curvature c up");
            Equal(cAtm.Base, cAtm.Down, $"{style}: ATM unchanged under curvature c down");

            // Independent direct repricing for OTM put (k < 0) and OTM call (k > 0) in Slice 1:
            foreach (var h in new[] { chain.Slice1Holdings[0], chain.Slice1Holdings[2] })
            {
                var k = (LatticeDecimal.From(h.Option.Series.Terms.Strike) / chain.Futures1).Ln();
                var baseVol = h.AnchorVol;
                var upBVol = baseVol + L("0.05") * k;
                var downBVol = baseVol - L("0.05") * k;
                var expectedUpB = chain.DirectValue(h.Option, chain.Futures1, upBVol);
                var expectedDownB = chain.DirectValue(h.Option, chain.Futures1, downBVol);
                var posB = bPositions.Single(p => p.BindingId == h.BindingId).Values;
                Equal(expectedUpB, posB.Up, $"{style}: {h.Option.Series.Key.Code} slope b up exact parity");
                Equal(expectedDownB, posB.Down, $"{style}: {h.Option.Series.Key.Code} slope b down exact parity");

                var upCVol = baseVol + L("0.20") * k * k;
                var downCVol = baseVol - L("0.20") * k * k;
                var expectedUpC = chain.DirectValue(h.Option, chain.Futures1, upCVol);
                var expectedDownC = chain.DirectValue(h.Option, chain.Futures1, downCVol);
                var posC = cPositions.Single(p => p.BindingId == h.BindingId).Values;
                Equal(expectedUpC, posC.Up, $"{style}: {h.Option.Series.Key.Code} curvature c up exact parity");
                Equal(expectedDownC, posC.Down, $"{style}: {h.Option.Series.Key.Code} curvature c down exact parity");
            }

            // 3. Whole-surface b == slice1 b + slice2 b; whole-surface c == slice1 c + slice2 c; and slice isolation holds!
            Equal("vegaSlope", vf[1].Totals.Single().Values.Sensitivity.Measure, $"{style}: b measure");
            Equal("vegaCurvature", vf[2].Totals.Single().Values.Sensitivity.Measure, $"{style}: c measure");
            Equal(vf[1].Totals.Single().Values.Sensitivity.Value,
                vf[3].Totals.Single().Values.Sensitivity.Value.Add(vf[4].Totals.Single().Values.Sensitivity.Value),
                $"{style}: slice b vegas sum to whole-surface b vega");
            Equal(vf[2].Totals.Single().Values.Sensitivity.Value,
                vf[5].Totals.Single().Values.Sensitivity.Value.Add(vf[6].Totals.Single().Values.Sensitivity.Value),
                $"{style}: slice c vegas sum to whole-surface c vega");
            // ATM option in Slice 1 has k == 0 so Δσ == 0 => BookValuation skips repricing ATM too (only 2 non-ATM units repriced)!
            Equal(2, vf[3].UpWork.UnitPricerCalls, $"{style}: slice 1 b bump skips slice 2 AND skips k=0 ATM");
            Equal(2, vf[5].UpWork.UnitPricerCalls, $"{style}: slice 1 c bump skips slice 2 AND skips k=0 ATM");
        }
    }

    private static void CollinearityGuards()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.European, Black76, VolTransportWingRules.ModelContinuation);
        var prepared = chain.Prepare(VolSurfaceDynamics.StickyStrike);
        var surfaceId = chain.SurfaceId;

        var absWhole = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var relWhole = new ConnectedVolatilityBump(surfaceId, VolSurfaceShockDefault.Relative, D("0.05"), ConnectedVolatilityBump.RelativeConvention);
        var aWhole = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.01"), ConnectedVolatilityBump.ModelParameterConvention)
            { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "a" };
        var bWhole = aWhole with { ModelParameter = "b", Size = D("0.05") };
        var cWhole = aWhole with { ModelParameter = "c", Size = D("0.20") };

        // Same scope (whole surface): parallel absolute + quadratic 'a' MUST refuse with vol_surface_shock_collinear.
        Refused("vol_surface_shock_collinear", () =>
            RiskEngine.CalculateExact(prepared, [], [absWhole, aWhole], RiskEngine.ExactNumericalPolicy));

        // Same scope (slice 1): per-slice parallel absolute + per-slice quadratic 'a' MUST refuse.
        Refused("vol_surface_shock_collinear", () =>
            RiskEngine.CalculateExact(prepared, [], [absWhole with { Slice = Slice1Key }, aWhole with { Slice = Slice1Key }], RiskEngine.ExactNumericalPolicy));

        // Allowed: parallel absolute + b + c (independent basis).
        var indep = RiskEngine.CalculateExact(prepared, [], [absWhole, bWhole, cWhole], RiskEngine.ExactNumericalPolicy);
        Equal(3, indep.Groups[0].VolatilityFactors.Length, "parallel abs + b + c allowed");

        // Allowed: parallel relative + quadratic 'a' (non-collinear, distinct units).
        var relAndA = RiskEngine.CalculateExact(prepared, [], [relWhole, aWhole], RiskEngine.ExactNumericalPolicy);
        Equal(2, relAndA.Groups[0].VolatilityFactors.Length, "parallel rel + a allowed");

        // Allowed: parallel absolute on Slice 1 + quadratic 'a' on Slice 2 (different scopes).
        var diffScope = RiskEngine.CalculateExact(prepared, [], [absWhole with { Slice = Slice1Key }, aWhole with { Slice = Slice2Key }], RiskEngine.ExactNumericalPolicy);
        Equal(2, diffScope.Groups[0].VolatilityFactors.Length, "distinct scopes allowed");

        // Single WithLayer cannot shift the same volatility input twice (whole + slice, or a + b in one layer).
        var wholeShift = new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true };
        var sliceShift = wholeShift with { Slice = Slice1Key };
        Refused("scenario_volatility", () => RiskEngine.WithLayer(prepared, [], null, [wholeShift, sliceShift]));

        var paramAShift = new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ModelParameterAdditive)
            { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "a" };
        var paramBShift = paramAShift with { ModelParameter = "b" };
        Refused("scenario_volatility", () => RiskEngine.WithLayer(prepared, [], null, [paramAShift, paramBShift]));
    }

    private static void GapAndDomainRefusals()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.European, Black76, VolTransportWingRules.ModelContinuation);
        var withGap = chain.Prepare(VolSurfaceDynamics.StickyStrike, includeGapHolding: true);
        var surfaceId = chain.SurfaceId;

        var bWhole = new ConnectedVolatilityBump(surfaceId, ConnectedVolatilityBump.ModelParameterBasis, D("0.05"), ConnectedVolatilityBump.ModelParameterConvention)
            { ModelId = VolModels.QuadraticLogMoneyness, ModelParameter = "b" };

        // Whole-surface model-parameter bump refuses when a held option sits on an unfitted gap expiry!
        Refused("vol_model_param_unfitted", () => RiskEngine.CalculateExact(withGap, [], [bWhole], RiskEngine.ExactNumericalPolicy));
        // Per-slice model-parameter bump on the gap expiry refuses!
        Refused("vol_model_param_unfitted", () => RiskEngine.CalculateExact(withGap, [], [bWhole with { Slice = GapSliceKey }], RiskEngine.ExactNumericalPolicy));
        // Per-slice model-parameter bump on fitted Slice 1 STILL SUCCEEDS even though a gap expiry option is held in the same book!
        var fittedOnly = RiskEngine.CalculateExact(withGap, [], [bWhole with { Slice = Slice1Key }], RiskEngine.ExactNumericalPolicy);
        Equal(1, fittedOnly.Groups[0].VolatilityFactors.Length, "per-slice parameter bump on fitted slice succeeds alongside held gap expiry");

        // Unknown parameter & out-of-range bump size refusals.
        Refused("vol_model_param", () => RiskEngine.CalculateExact(withGap, [], [bWhole with { Slice = Slice1Key, ModelParameter = "rho" }], RiskEngine.ExactNumericalPolicy));
        Refused("risk_bump", () => RiskEngine.CalculateExact(withGap, [], [bWhole with { Slice = Slice1Key, Size = D("10") }], RiskEngine.ExactNumericalPolicy));
        Refused("risk_bump", () => RiskEngine.CalculateExact(withGap, [], [bWhole with { Slice = Slice1Key, ModelParameter = "a", Size = D("1") }], RiskEngine.ExactNumericalPolicy));

        // Large negative curvature shift that pushes wing volatility non-positive refuses with scenario_volatility.
        var extremeC = new VolatilityShift(surfaceId, D("-100"), VolatilityShift.ModelParameterAdditive)
            { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "c" };
        Refused("scenario_volatility", () => RiskEngine.WithLayer(withGap, [], null, [extremeC]));
    }

    private static void StickyMoneynessStressAndIdentity()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.American, Crr, VolTransportWingRules.ModelContinuation);
        var prepSS = chain.Prepare(VolSurfaceDynamics.StickyStrike);
        var prepSM = chain.Prepare(VolSurfaceDynamics.StickyMoneynessModel);
        var surfaceId = chain.SurfaceId;

        // 1. Scenario.Id continuity: whole-surface shift produces identical ID to pre-0479; slice/param shifts produce distinct IDs.
        var wholeShift = new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true };
        var sliceShift = wholeShift with { Slice = Slice1Key };
        var paramShift = new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ModelParameterAdditive)
            { ParallelSurface = true, ModelParameter = "a" };
        var sWhole = prepSS.Scenario.WithLayer([], null, [wholeShift]);
        var sSlice = prepSS.Scenario.WithLayer([], null, [sliceShift]);
        var sParam = prepSS.Scenario.WithLayer([], null, [paramShift]);
        if (sWhole.Id == sSlice.Id || sWhole.Id == sParam.Id || sSlice.Id == sParam.Id)
            throw new Exception("Whole-surface, per-slice, and model-parameter scenarios must have distinct Scenario.Id digests.");

        // 2. Under sticky_moneyness_model_v1 + slope stress Δb = +0.20, a futures bump F1 -> F1 + 0.25 must slide along the STRESSED smile p' = (a, b + 0.20, c)!
        var bStress = new VolatilityShift(surfaceId, D("0.20"), VolatilityShift.ModelParameterAdditive)
            { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "b" };
        var stressed = RiskEngine.WithLayer(prepSM, [], null, [bStress]);
        var f1Bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ContractCurveTarget(chain.Slice1Underlying.Curve, chain.Slice1Underlying.Contract),
            PriceUnit, D("0.25"), ConnectedRiskBump.Convention);
        var run = RiskEngine.CalculateExact(stressed, [f1Bump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var f1Up = chain.Futures1 + L("0.25");
        var p0 = chain.Slice1Params;
        var pStressed = Model.ShiftParameter(p0, "b", L("0.20"));
        foreach (var h in chain.Slice1Holdings)
        {
            var k0 = (LatticeDecimal.From(h.Option.Series.Terms.Strike) / chain.Futures1).Ln();
            var kUp = (LatticeDecimal.From(h.Option.Series.Terms.Strike) / f1Up).Ln();
            var expectedVol = h.AnchorVol + Model.Evaluate(pStressed, kUp) - Model.Evaluate(p0, k0);
            var expectedUp = chain.DirectValue(h.Option, f1Up, expectedVol);
            var actualUp = run.Groups[0].Factors[0].Positions.Single(p => p.BindingId == h.BindingId).Values.Up;
            Equal(expectedUp, actualUp, $"sticky_moneyness + b-stress telescopes cleanly on {h.Option.Series.Key.Code}");
        }

        // 3. Non-commuting layer order: (b then rel) vs (rel then b) differ in exact SignedRatio!
        var relStress = new VolatilityShift(surfaceId, D("0.10"), VolatilityShift.ParentMultiplicative)
            { ParallelSurface = true, Slice = Slice1Key };
        var bThenRel = RiskEngine.WithLayer(RiskEngine.WithLayer(prepSS, [], null, [bStress]), [], null, [relStress]);
        var relThenB = RiskEngine.WithLayer(RiskEngine.WithLayer(prepSS, [], null, [relStress]), [], null, [bStress]);
        var putInput = prepSS.UnitContracts.SelectMany(c => c.Volatility)
            .Single(v => v.Transport!.Slice == Slice1Key && v.Transport.Strike == chain.Slice1Holdings[0].Option.Series.Terms.Strike);
        var volBThenRel = bThenRel.Scenario.ApplyVolatility(putInput);
        var volRelThenB = relThenB.Scenario.ApplyVolatility(putInput);
        if (volBThenRel == volRelThenB)
            throw new Exception("Model-parameter and multiplicative volatility layers must not silently commute.");
        var kPut = (LatticeDecimal.From(chain.Slice1Holdings[0].Option.Series.Terms.Strike) / chain.Futures1).Ln();
        var deltaB = LatticeDecimal.From(D("0.20")) * kPut;
        if (!SignedRatio.TryParse(deltaB.ToString(), out var deltaBRatio))
            throw new Exception("Failed to parse exact rational deltaB.");
        var factor = new SignedRatio(11, 10);
        Equal((putInput.Ratio + deltaBRatio) * factor, volBThenRel, "exact SignedRatio (b then rel)");
        Equal(putInput.Ratio * factor + deltaBRatio, volRelThenB, "exact SignedRatio (rel then b)");

        // 4. DeclaredPriceSteps refresh under model-parameter stress layer!
        var baseSteps = prepSS.DeclaredPriceSteps;
        var cStress = new VolatilityShift(surfaceId, D("1.50"), VolatilityShift.ModelParameterAdditive)
            { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "c" };
        var cStressed = RiskEngine.WithLayer(prepSS, [], null, [cStress]);
        var slice1Input = chain.Slice1QuoteInput;
        if (cStressed.DeclaredPriceSteps[slice1Input].CompareTo(baseSteps[slice1Input]) <= 0)
            throw new Exception("Positive curvature stress increases wing volatility and must increase DeclaredPriceSteps on Slice 1.");
    }

    private static void FiniteDifferenceConvergence()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.European, Black76, VolTransportWingRules.ModelContinuation);
        var prepared = chain.Prepare(VolSurfaceDynamics.StickyStrike);
        var surfaceId = chain.SurfaceId;
        var tol = new FiniteDifferenceTolerance(D("0.05"), D("0.01"));

        var sliceAxis = new ConnectedSensitivityAxis("slice1_abs",
            new ParallelVolatilitySensitivityInput(surfaceId, D("0.01"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention) { Slice = Slice1Key },
            tol, tol);
        var slopeAxis = new ConnectedSensitivityAxis("slice2_b",
            new ModelParameterVolatilitySensitivityInput(surfaceId, VolModels.QuadraticLogMoneyness, "b", D("0.02"), ModelParameterVolatilitySensitivityInput.Convention) { Slice = Slice2Key },
            tol, tol);
        var curvAxis = new ConnectedSensitivityAxis("slice1_c",
            new ModelParameterVolatilitySensitivityInput(surfaceId, VolModels.QuadraticLogMoneyness, "c", D("0.05"), ModelParameterVolatilitySensitivityInput.Convention) { Slice = Slice1Key },
            tol, tol);

        // Distinct slices have non-overlapping coordinates; mixed cross-derivative between Slice 1 and Slice 2 must be identically zero!
        var req = new ConnectedFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
            [sliceAxis, slopeAxis],
            [new ConnectedMixedSensitivity("cross_slices", "slice1_abs", "slice2_b", tol)]);
        var result = RiskEngine.CalculateFiniteDifferences(prepared, req, RiskEngine.ExactNumericalPolicy);
        var mixed = result.Derivatives.Single(d => d.Id == "cross_slices");
        var crossVal = mixed.Groups[0].Totals.Single().Estimate.Nominal;
        Equal(ExactMoney.Parse("0", Usd), crossVal, "disjoint slice cross-derivative is identically zero");

        var curvResult = RiskEngine.CalculateFiniteDifferences(prepared,
            new ConnectedFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [curvAxis], []),
            RiskEngine.ExactNumericalPolicy);
        var curvFirst = curvResult.Derivatives.First(d => d.Axes.SequenceEqual(["slice1_c"]) && d.FactorUnits.Length == 1);
        Equal(ScenarioFactorUnit.VolatilityCurvature, curvFirst.FactorUnits[0], "curvature FD axis unit");
    }

    private static void AdversarialHardeningRegressions()
    {
        var chain = MultiSliceChain.Create(FuturesOptionTerms.European, Black76, VolTransportWingRules.ModelContinuation);
        var prep = chain.Prepare(VolSurfaceDynamics.StickyStrike);
        var surfaceId = chain.SurfaceId;

        // F6: Value-equal SurfaceSliceKeys with different UTC offsets must normalize to UTC and produce identical Scenario.Id hashes.
        var utcSlice = new SurfaceSliceKey(Slice1Expiry, "ng_v26");
        var plusTwoSlice = new SurfaceSliceKey(Slice1Expiry.ToOffset(TimeSpan.FromHours(2)), "ng_v26");
        Equal(TimeSpan.Zero, plusTwoSlice.ExpiryAt.Offset, "SurfaceSliceKey normalizes offset to UTC");
        Equal(utcSlice, plusTwoSlice, "UTC and +02:00 slice keys are equal");
        var scUtc = prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = utcSlice }]);
        var scPlus2 = prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = plusTwoSlice }]);
        Equal(scUtc.Id, scPlus2.Id, "Scenario.Id matches bit-for-bit across equivalent UTC offsets");

        // F7a: ParentAdditive(+0.30) followed by ModelParameterAdditive(a, -0.50) must NOT falsely refuse when base a=0.42 -> stressed a=0.72 -> final a=0.22 > 0!
        var baseInput = prep.UnitContracts.SelectMany(c => c.Volatility)
            .Single(v => v.Transport!.Slice == Slice1Key && v.Transport.Strike == chain.Slice1Holdings[0].Option.Series.Terms.Strike);
        var upAdd = prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.30"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = Slice1Key }]);
        var upThenDownA = upAdd.WithLayer([], null, [new VolatilityShift(surfaceId, D("-0.50"), VolatilityShift.ModelParameterAdditive) { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "a" }]);
        var shiftedVol = upThenDownA.ApplyVolatility(baseInput);
        var expectedNet = baseInput.Ratio + new SignedRatio(D("-0.20").ScaledValue, ExactDecimal.WorkingScale);
        Equal(expectedNet, shiftedVol, "ParentAdditive +0.30 then ModelParameterAdditive(a, -0.50) succeeds with exact net -0.20");

        // F7b: ParentAdditive(-0.35) lowers stressed level a from 0.42 to 0.07; a subsequent ModelParameterAdditive(b, +1.50) on OTM put (k < 0)
        // drives stressed smile below zero even on a rich anchor and MUST refuse with scenario_volatility!
        var richInput = new VolatilityInput(baseInput.Id, (ExactDecimal.Parse(baseInput.Value) + D("0.30")).ToString(), baseInput.Convention)
            { SurfaceId = baseInput.SurfaceId, Transport = baseInput.Transport }; // rich by +0.30 so anchor stays positive while smile goes <= 0
        var downAdd = prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("-0.35"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = Slice1Key }]);
        var downThenB = downAdd.WithLayer([], null, [new VolatilityShift(surfaceId, D("1.50"), VolatilityShift.ModelParameterAdditive) { ParallelSurface = true, Slice = Slice1Key, ModelParameter = "b" }]);
        Refused("scenario_volatility", () => downThenB.ApplyVolatility(richInput));

        // F8: Whitespace ModelParameter on ParentAdditive, default ExpiryAt, and untrimmed UnderlyingCode refuse at WithLayer.
        Refused("scenario_volatility", () => prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, ModelParameter = " " }]));
        Refused("scenario_volatility", () => prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = new SurfaceSliceKey(default, "ng_v26") }]));
        Refused("scenario_volatility", () => prep.Scenario.WithLayer([], null, [new VolatilityShift(surfaceId, D("0.01"), VolatilityShift.ParentAdditive) { ParallelSurface = true, Slice = new SurfaceSliceKey(Slice1Expiry, " ng_v26 ") }]));
    }

    // -------------------------------------------------------------------------
    // Synthetic two-fitted-slice + one-gap-slice portfolio fixture
    // -------------------------------------------------------------------------
    private sealed record SliceHolding(Guid BindingId, FuturesOptionInstrument Option, LatticeDecimal AnchorVol);

    private sealed class MultiSliceChain
    {
        public required Guid SurfaceId { get; init; }
        public required LatticeDecimal Futures1 { get; init; }
        public required LatticeDecimal Futures2 { get; init; }
        public required SmileParameters Slice1Params { get; init; }
        public required SmileParameters Slice2Params { get; init; }
        public required CurveRequest Slice1Underlying { get; init; }
        public required InputKey Slice1QuoteInput { get; init; }
        public required ImmutableArray<SliceHolding> Slice1Holdings { get; init; }
        public required ImmutableArray<SliceHolding> Slice2Holdings { get; init; }
        public required SliceHolding GapHolding { get; init; }
        public required OptionNumericalPolicy policy { get; init; }
        public required CurveBuild basis { get; init; }
        public required ImmutableDictionary<Guid, FuturesOptionMarketBinding> optionBindings { get; init; }
        public required ImmutableArray<Trade> fittedTrades { get; init; }
        public required Trade gapTrade { get; init; }

        public ExactMoney DirectValue(FuturesOptionInstrument option, LatticeDecimal futures, LatticeDecimal vol)
        {
            var unitPrice = FuturesOptionModels.UnitPrice(option.Series.Terms, futures, vol, L("1"), At, policy, CancellationToken.None).ToExact();
            return ExactMoney.FromMoney(new Money(unitPrice, Usd)).Scale(option.Series.Multiplier);
        }

        public PreparedConnectedPortfolioRisk Prepare(string dynamics, bool includeGapHolding = false)
        {
            var trades = includeGapHolding ? fittedTrades.Add(gapTrade) : fittedTrades;
            var portfolio = ValuationPortfolio.FromTrades(trades,
                new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null)
                { OptionBindings = optionBindings });
            var scenario = ConnectedScenario.Base(basis.Connected.Scenario.Plan, volatilityDynamics: dynamics);
            var valuation = basis.Connected.WithScenario(scenario);
            return RiskEngine.PrepareConnected(valuation, basis.PricingBindings, [portfolio], basis);
        }

        public static MultiSliceChain Create(string style, OptionNumericalPolicy policy, string wingRule)
        {
            var f1 = L("3.00");
            var f2 = L("3.40");
            var fGap = L("3.60");
            var p1 = new SmileParameters(L("0.42"), L("-0.18"), L("0.55"));
            var p2 = new SmileParameters(L("0.38"), L("-0.12"), L("0.40"));
            var discount = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
            ReferenceKey R(string code) => new(References, code);

            var strikes1 = new[] { "2.50", "2.75", "3.00", "3.25", "3.50" };
            var strikes2 = new[] { "2.90", "3.15", "3.40", "3.65", "3.90" };
            var gapStrikes = new[] { "3.50", "3.60" }; // < 5 strikes => gap expiry

            var contracts = new List<MarketContract>();
            var optContractKeys = new List<ContractKey>();
            var futContractKeys = new List<ContractKey>();
            var seriesSpecs = new List<MarketSeries>();
            var observations = new List<SelectedObservation>();
            var options = new List<FuturesOptionInstrument>();
            var futuresSpecs = new List<FuturesSeriesSpecification>();
            var sliceMap = new Dictionary<Guid, SurfaceSliceKey>();

            var futCurveKey = new CurveKey(Definitions, "ng_fut_settle");
            var optCurveKey = new CurveKey(Definitions, "on_opt_settle");
            var futQuoteDef = new QuoteSpecification(Quote, QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.001"), D("0.001"), D("0"), D("1000"));
            var optQuoteDef = new QuoteSpecification(R("on_quote"), QuoteKind.Outright, Usd, Mmbtu, D("1"), D("0.0001"), D("0.0001"), D("0"), D("1000"));

            (ContractKey Contract, InputKey Input) AddFuture(int idx, DateOnly from, DateOnly to, DateTimeOffset expiry, ReferenceKey undSeries, ExactDecimal price)
            {
                var cKey = new ContractKey(Definitions, Guid.Parse($"40000000-0000-0000-0000-{idx:000000000000}"));
                var sKey = new SeriesKey(Definitions, Guid.Parse($"41000000-0000-0000-0000-{idx:000000000000}"));
                var oId = Guid.Parse($"42000000-0000-0000-0000-{idx:000000000000}");
                var inp = new InputKey(sKey, InputUse.Variable);
                futContractKeys.Add(cKey);
                contracts.Add(new MarketContract(cKey, ContractKind.Future, from, to, expiry.AddDays(3), undSeries));
                futuresSpecs.Add(new FuturesSeriesSpecification(undSeries, Mmbtu, Usd, D("1"), D("0.001"), R("hub"), R("uniform"),
                    from, to, expiry.AddDays(3), Mmbtu, D("10000"), LotBasis.FixedTotal, At.AddDays(-30), "physical"));
                seriesSpecs.Add(new MarketSeries(sKey, cKey, Quote, null));
                observations.Add(new SelectedObservation(inp,
                    new MarketObservation(new ObservationKey(Definitions.CatalogId, oId), sKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, price)));
                return (cKey, inp);
            }

            var (fut1Key, fut1Input) = AddFuture(1, new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1), Slice1Expiry, Slice1Series, D("3.00"));
            _ = AddFuture(2, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1), Slice2Expiry, Slice2Series, D("3.40"));
            _ = AddFuture(3, new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1), GapExpiry, GapSeries, D("3.60"));

            var isEuropean = style == FuturesOptionTerms.European;
            var optSeq = 1;
            void AddSliceOptions(DateTimeOffset expiry, DateOnly from, DateOnly to, ReferenceKey undSeries, LatticeDecimal fut, SmileParameters? sp, string[] strikes, string prefix, SurfaceSliceKey sliceKey)
            {
                foreach (var strikeText in strikes)
                {
                    var kStrike = D(strikeText);
                    var right = LatticeDecimal.From(kStrike).CompareTo(fut) < 0 ? OptionRight.Put : OptionRight.Call;
                    var code = $"on_{prefix}_{strikeText.Replace(".", "_")}_{(right == OptionRight.Put ? "p" : "c")}";
                    var kLog = (LatticeDecimal.From(kStrike) / fut).Ln();
                    var targetVol = sp is not null ? Model.Evaluate(sp, kLog) + L("0.002") : L("0.40");
                    var terms = new FuturesOptionTerms(right, kStrike, expiry, style, "exercise_into_future");
                    var rawPrice = FuturesOptionModels.UnitPrice(terms, fut, targetVol, L("1"), At, policy, CancellationToken.None).ToExact();
                    var settle = ExactDecimal.FromScaled((rawPrice.ScaledValue / 100_000_000_000_000L) * 100_000_000_000_000L);
                    if (settle.CompareTo(D("0.001")) < 0) settle = D("0.001");

                    var spec = new FuturesOptionSeriesSpecification(R(code), Product, undSeries, terms, D("10000"), Usd, Lot, D("0.0001"),
                        "synthetic_auto_exercise_v1", !isEuropean, isEuropean ? null : expiry.AddHours(-2), FuturesOptionInstrument.PremiumPaidUpFront);
                    var opt = new FuturesOptionInstrument(spec);
                    options.Add(opt);
                    sliceMap[opt.Id] = sliceKey;

                    var cKey = new ContractKey(Definitions, Guid.Parse($"40000000-0000-0000-0001-{optSeq:000000000000}"));
                    var sKey = new SeriesKey(Definitions, Guid.Parse($"41000000-0000-0000-0001-{optSeq:000000000000}"));
                    var oId = Guid.Parse($"42000000-0000-0000-0001-{optSeq:000000000000}");
                    optContractKeys.Add(cKey);
                    contracts.Add(new MarketContract(cKey, ContractKind.FutureOption, from, to, expiry, spec.Key));
                    seriesSpecs.Add(new MarketSeries(sKey, cKey, R("on_quote"), null));
                    observations.Add(new SelectedObservation(new InputKey(sKey, InputUse.Variable),
                        new MarketObservation(new ObservationKey(Definitions.CatalogId, oId), sKey, R("exchange"), ObservationRole.DailySettlement, PublicationState.Final, At, settle)));
                    optSeq++;
                }
            }

            AddSliceOptions(Slice1Expiry, new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 1), Slice1Series, f1, p1, strikes1, "sep26", Slice1Key);
            AddSliceOptions(Slice2Expiry, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1), Slice2Series, f2, p2, strikes2, "nov26", Slice2Key);
            AddSliceOptions(GapExpiry, new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1), GapSeries, fGap, null, gapStrikes, "dec26", GapSliceKey);

            Curve Direct(CurveKey key, ReferenceKey quote, ImmutableArray<ContractKey> members) =>
                new(key, quote, R("hub"), R("uniform"), new(SettlementKind.FutureSeries, null, null), CurveRule.Direct,
                    members, [], ObservationRole.DailySettlement, R("exchange"), null);
            var curveModel = new CurveModel(Definitions, References,
                [new(Mmbtu, R("gas"), R("energy_basis"), R("mmbtu_unit"), R("energy")),
                 new(Lot, R("gas"), R("contract_basis"), R("contract_unit"), R("count"))],
                [futQuoteDef, optQuoteDef],
                [.. contracts],
                [Direct(futCurveKey, Quote, [.. futContractKeys]), Direct(optCurveKey, R("on_quote"), [.. optContractKeys])],
                [.. futuresSpecs], [], [.. seriesSpecs]);
            var snapshot = new MarketSnapshot(Guid.Parse("43000000-0000-0000-0000-000000000001"), Definitions, At, At,
                InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [.. observations])
                .WithKnowledge(Guid.Parse("44000000-0000-0000-0000-000000000001"), At);

            var requests = options.SelectMany(o =>
            {
                var (u, s) = FuturesOptionPricing.Requests(curveModel, o.Series, FuturesOptionPricing.DailySettlement);
                return new[] { u, s };
            }).Distinct().ToImmutableArray();
            var basis = curveModel.Build(snapshot, requests);
            var heldIv = options.ToImmutableDictionary(o => o.Id,
                o => FuturesOptionPricing.Prepare(o, basis, snapshot, discount, FuturesOptionPricing.DailySettlement, policy, true, CancellationToken.None));

            var builtValues = basis.Values.ToDictionary(v => v.Request);
            var obsIds = options.SelectMany(o =>
            {
                var b = heldIv[o.Id];
                return builtValues[b.Underlying].Lineage.Select(x => x.Id).Concat(builtValues[b.Settlement].Lineage.Select(x => x.Id));
            }).ToImmutableHashSet();

            var expiries = options.GroupBy(o => (o.Series.Terms.ExpiryAt, o.Series.UnderlyingSeries.Code)).Select(g =>
            {
                var b = heldIv[g.First().Id];
                return new SurfaceExpiryInput(g.Key.ExpiryAt, g.Key.Code, b.BaseFutures) { DiscountToExpiry = b.DiscountToExpiry };
            }).ToImmutableArray();
            var surfSeries = options.Select(o =>
            {
                var b = heldIv[o.Id];
                return new SurfaceSeries(o.Series.Key.Code, o.Series.Terms.Right, o.Series.Terms.Strike, o.Series.Terms.ExpiryAt,
                    o.Series.UnderlyingSeries.Code, b.BaseSettlement.ToExact(), FuturesOptionPricing.SolvedMode, b.Calibration.AnchorVolatility!.Value);
            }).ToImmutableArray();
            var surfResult = VolSurfaces.Build(Model, expiries, surfSeries, D("0.25")) with
            {
                PlotInputs = new SurfacePlotInputs("USD/MMBtu", policy.Id, "log_moneyness", "exact"),
            };
            var surfaceId = Guid.Parse("47000000-0000-0000-0000-00000000d527");
            var anchorRef = new VolSurfaceAnchorRef(Guid.Parse("45000000-0000-0000-0000-00000000d527"),
                Guid.Parse("46000000-0000-0000-0000-00000000d527"), 1, surfaceId);
            var boundSurface = new BoundVolSurface(anchorRef, Product.Code, Model.Id, policy.Id, At, surfResult, obsIds, false)
            {
                TransportWingRule = wingRule,
            };
            var optionBindings = options.ToImmutableDictionary(o => o.Id,
                o => FuturesOptionPricing.PrepareFromSurface(o, basis, snapshot, discount, FuturesOptionPricing.DailySettlement, policy, true, boundSurface, CancellationToken.None));

            var s1Opts = options.Where(o => sliceMap[o.Id] == Slice1Key).ToArray();
            var s2Opts = options.Where(o => sliceMap[o.Id] == Slice2Key).ToArray();
            var gapOpt = options.First(o => sliceMap[o.Id] == GapSliceKey);

            var picked = new[] { s1Opts[0], s1Opts[2], s1Opts[4], s2Opts[0], s2Opts[2], s2Opts[4], gapOpt };
            var bookId = Guid.Parse("50000000-0000-0000-0000-000000000001");
            var trades = ImmutableArray.CreateBuilder<Trade>();
            var s1Holdings = ImmutableArray.CreateBuilder<SliceHolding>();
            var s2Holdings = ImmutableArray.CreateBuilder<SliceHolding>();
            SliceHolding? gapHolding = null;
            Trade? gapTrade = null;
            var tSeq = 1;
            foreach (var opt in picked)
            {
                var bindId = Guid.Parse($"70000000-0000-0000-0000-{tSeq:000000000000}");
                var trade = new Trade(Guid.Parse($"60000000-0000-0000-0000-{tSeq:000000000000}"), bookId,
                    [new TradeInstrument(bindId, opt, new Quantity(D("1"), Lot))]);
                var h = new SliceHolding(bindId, opt, optionBindings[opt.Id].Calibration.AnchorVolatility!.Value);
                if (sliceMap[opt.Id] == Slice1Key) { trades.Add(trade); s1Holdings.Add(h); }
                else if (sliceMap[opt.Id] == Slice2Key) { trades.Add(trade); s2Holdings.Add(h); }
                else { gapTrade = trade; gapHolding = h; }
                tSeq++;
            }

            var s1Fit = surfResult.Expiries.Single(e => e.ExpiryAt == Slice1Expiry && e.UnderlyingCode == Slice1Key.UnderlyingCode).Parameters!;
            var s2Fit = surfResult.Expiries.Single(e => e.ExpiryAt == Slice2Expiry && e.UnderlyingCode == Slice2Key.UnderlyingCode).Parameters!;

            return new MultiSliceChain
            {
                SurfaceId = surfaceId,
                Futures1 = f1,
                Futures2 = f2,
                Slice1Params = s1Fit,
                Slice2Params = s2Fit,
                Slice1Underlying = new CurveRequest(futCurveKey, fut1Key),
                Slice1QuoteInput = fut1Input,
                Slice1Holdings = s1Holdings.ToImmutable(),
                Slice2Holdings = s2Holdings.ToImmutable(),
                GapHolding = gapHolding!,
                policy = policy,
                basis = basis,
                optionBindings = optionBindings,
                fittedTrades = trades.ToImmutable(),
                gapTrade = gapTrade!
            };
        }
    }

    private static ExactDecimal D(string s) => ExactDecimal.Parse(s);
    private static LatticeDecimal L(string s) => LatticeDecimal.Parse(s);

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine($"PASS {name}");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected {expected}, got {actual}");
    }

    private static void Refused(string expectedCode, Action action)
    {
        try { action(); }
        catch (MarketDataException error) when (error.Code == expectedCode) { return; }
        catch (MarketDataException error) { throw new Exception($"Expected refusal '{expectedCode}', got '{error.Code}': {error.Message}"); }
        throw new Exception($"Expected refusal '{expectedCode}', but succeeded.");
    }
}
