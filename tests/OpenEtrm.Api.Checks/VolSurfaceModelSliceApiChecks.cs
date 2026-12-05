using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenEtrm.Api;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

// Increment 5 (D528) API-layer contract checks without a database:
// - VolSurfaceBindingStore.RefusalCode / Refusal cover vol_surface_shock_collinear, vol_model_param, vol_model_param_unfitted,
// - Wire records (VolSurfaceShockTargetRequest, VolSurfaceBumpRequest, VolSurfaceShiftRequest, PortfolioVolSurfaceTarget/Bump/Shift)
//   omit null slice/parameter for pre-0479 byte identity and round-trip per-slice & model-parameter payloads cleanly,
// - PortfolioValuation.Calculate computes exact per-slice parallel additivity and whole-surface/per-slice model-parameter vegas,
// - Collinearity refusal (vol_surface_shock_collinear), unknown parameter (vol_model_param), bounds (risk_bump), and stress validation
//   (ValidateStressLayers + PortfolioJointRisk.Resolve) match the domain and SQL contracts.
internal static class VolSurfaceModelSliceApiChecks
{
    private static readonly Guid RefCatalog = Guid.Parse("00000000-0000-0000-0000-00000000d527");
    private static readonly Guid RefRevision = Guid.Parse("00000000-0000-0000-0000-00000000d528");
    private static readonly DateTimeOffset Expiry1 = DateTimeOffset.Parse("2026-11-24T19:30:00Z", CultureInfo.InvariantCulture);
    private static readonly DateTimeOffset Expiry2 = DateTimeOffset.Parse("2026-12-24T19:30:00Z", CultureInfo.InvariantCulture);

    internal static void Run()
    {
        RefusalMappings();
        WireContractAndByteIdentity();
        PortfolioCalculateSliceAndModelVegas();
        Console.WriteLine("Vol surface model-parameter and per-slice API checks passed.");
    }

    private static void RefusalMappings()
    {
        foreach (var code in new[] { "vol_surface_shock_collinear", "vol_model_param", "vol_model_param_unfitted" })
        {
            if (!VolSurfaceBindingStore.RefusalCode(code) || string.IsNullOrWhiteSpace(VolSurfaceBindingStore.Refusal(code)))
                throw new Exception($"Missing deterministic refusal mapping for '{code}'.");
        }
        Console.WriteLine("PASS VolSurfaceBindingStore maps Increment 5 refusal codes cleanly");
    }

    private static void WireContractAndByteIdentity()
    {
        var defRev = Guid.NewGuid();
        var product = new VolSurfaceProductRef(RefCatalog, RefRevision, "nymex_on");
        var plainTarget = new VolSurfaceShockTargetRequest(defRev, product);
        var plainBump = new VolSurfaceBumpRequest(plainTarget, "absolute", "0.01", ConnectedVolatilityBump.AbsoluteConvention);
        var plainShift = new VolSurfaceShiftRequest(plainTarget, "0.02", VolatilityShift.ParentAdditive);

        var plainBumpJson = JsonSerializer.Serialize(plainBump, RiskJobs.Json);
        var plainShiftJson = JsonSerializer.Serialize(plainShift, RiskJobs.Json);
        if (plainBumpJson.Contains("slice", StringComparison.Ordinal) || plainBumpJson.Contains("parameter", StringComparison.Ordinal))
            throw new Exception($"Pre-0479 VolSurfaceBumpRequest must omit null slice/parameter: {plainBumpJson}");
        if (plainShiftJson.Contains("slice", StringComparison.Ordinal) || plainShiftJson.Contains("parameter", StringComparison.Ordinal))
            throw new Exception($"Pre-0479 VolSurfaceShiftRequest must omit null slice/parameter: {plainShiftJson}");

        var pin = new RetainedVolSurfaceBinding(defRev, product, Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(),
            VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein);
        var plainPortfolioTarget = PortfolioVolSurfaceTarget.FromPin(pin);
        var plainPortfolioShift = new PortfolioVolSurfaceShift(plainPortfolioTarget, ExactDecimal.Parse("0.02"), VolatilityShift.ParentAdditive);
        var plainPortfolioShiftJson = JsonSerializer.Serialize(plainPortfolioShift, RiskJobs.Json);
        if (plainPortfolioShiftJson.Contains("slice", StringComparison.Ordinal) || plainPortfolioShiftJson.Contains("parameter", StringComparison.Ordinal))
            throw new Exception($"Pre-0479 PortfolioVolSurfaceShift must omit null slice/parameter to keep Scenario.id hashes identical: {plainPortfolioShiftJson}");
        var expectedPlainId = $"{defRev:D}:{RefCatalog:D}:{RefRevision:D}:nymex_on";
        if (plainPortfolioTarget.Id != expectedPlainId)
            throw new Exception($"Pre-0479 PortfolioVolSurfaceTarget.Id changed: {plainPortfolioTarget.Id}");

        var sliceReq = new VolSurfaceSliceRequest(Expiry1, "ng_z26");
        var slicedTarget = new VolSurfaceShockTargetRequest(defRev, product, sliceReq);
        var paramBump = new VolSurfaceBumpRequest(slicedTarget, ConnectedVolatilityBump.ModelParameterBasis, "0.05",
            ConnectedVolatilityBump.ModelParameterConvention, "b");
        var paramShift = new VolSurfaceShiftRequest(slicedTarget, "-0.1", VolatilityShift.ModelParameterAdditive, "c");

        var rtBump = JsonSerializer.Deserialize<VolSurfaceBumpRequest>(JsonSerializer.Serialize(paramBump, RiskJobs.Json), RiskJobs.Json)!;
        var rtShift = JsonSerializer.Deserialize<VolSurfaceShiftRequest>(JsonSerializer.Serialize(paramShift, RiskJobs.Json), RiskJobs.Json)!;
        if (rtBump.Target.Slice?.ExpiryAt != Expiry1 || rtBump.Target.Slice?.UnderlyingCode != "ng_z26" || rtBump.Parameter != "b")
            throw new Exception($"Model-parameter VolSurfaceBumpRequest round-trip failed: {rtBump}");
        if (rtShift.Target.Slice?.ExpiryAt != Expiry1 || rtShift.Target.Slice?.UnderlyingCode != "ng_z26" || rtShift.Parameter != "c")
            throw new Exception($"Model-parameter VolSurfaceShiftRequest round-trip failed: {rtShift}");

        Console.WriteLine("PASS Increment 5 wire types preserve pre-0479 byte identity and round-trip per-slice/model-parameter payloads");
    }

    private static void PortfolioCalculateSliceAndModelVegas()
    {
        static JsonElement SetField(JsonElement row, string name, string value)
        {
            var obj = JsonNode.Parse(row.GetRawText())!.AsObject();
            obj[name] = value;
            return JsonSerializer.SerializeToElement(obj);
        }

        var fixture = PreviewDataChecks.Fixture(1);
        fixture.References["units"] = [JsonSerializer.SerializeToElement(new { code = "mwh", symbol = "MWh" })];
        fixture.Definitions["curves"] = [.. fixture.Definitions["curves"].Select(r => SetField(r, "name", "Synthetic " + r.Text("code")))];
        var data = new PreviewData(fixture.Manifest, fixture.Definitions, fixture.References, fixture.Observations);
        var ctxId = Guid.NewGuid();
        var snap = data.Snapshot(fixture.Frame).WithKnowledge(ctxId, fixture.Frame.At);
        var resolved = new ResolvedCalculationContext(ctxId, "synthetic-ms-api", snap.ValuationAt, snap.Knowledge!.KnownAt, snap.ValuationAt, snap.MarketCutoff);

        var req = new CurveRequest(new(data.DefinitionRevision, "future"), data.Contracts[0].Key);
        var exp = data.Model.Compile(snap, [req], false, resolved);
        var pt = exp.Points[(req, InputUse.Variable)];
        var plan = ConnectedCurves.Compile(exp.Definitions, [pt], resolved, new Visible());
        var basePrice = ConnectedScenario.Base(plan).Price(pt).ToUnitPriceExact().Value;

        var surfaceId = Guid.NewGuid();
        var slice1 = new SurfaceSliceKey(Expiry1, "ng_z26");
        var slice2 = new SurfaceSliceKey(Expiry2, "ng_f27");
        var smile1 = new SmileParameters(LatticeDecimal.Parse("0.4"), LatticeDecimal.Parse("-0.2"), LatticeDecimal.Parse("0.3"));
        var smile2 = new SmileParameters(LatticeDecimal.Parse("0.35"), LatticeDecimal.Parse("-0.1"), LatticeDecimal.Parse("0.2"));

        // Non-ATM strikes so log-moneyness k != 0 -> b and c sensitivities are strictly nonzero!
        var strike1 = ExactDecimal.Parse("110");
        var strike2 = ExactDecimal.Parse("90");
        var vol1 = new VolatilityInput(Guid.NewGuid(), "0.4", VolatilityInput.Annualized)
        {
            SurfaceId = surfaceId,
            Transport = new SurfaceSliceTransport(req, LatticeDecimal.Parse(basePrice.ToString()), strike1,
                VolModels.QuadraticLogMoneyness, "fitted", smile1, LatticeDecimal.Parse("-0.5"), LatticeDecimal.Parse("0.5"),
                VolTransportWingRules.ModelContinuation) { Slice = slice1 },
        };
        var vol2 = new VolatilityInput(Guid.NewGuid(), "0.35", VolatilityInput.Annualized)
        {
            SurfaceId = surfaceId,
            Transport = new SurfaceSliceTransport(req, LatticeDecimal.Parse(basePrice.ToString()), strike2,
                VolModels.QuadraticLogMoneyness, "fitted", smile2, LatticeDecimal.Parse("-0.5"), LatticeDecimal.Parse("0.5"),
                VolTransportWingRules.ModelContinuation) { Slice = slice2 },
        };

        var bookId = Guid.NewGuid();
        var inst1 = new VolProbeInstrument(req, plan.Points[pt].Unit, vol1, ExactDecimal.Parse("100"));
        var inst2 = new VolProbeInstrument(req, plan.Points[pt].Unit, vol2, ExactDecimal.Parse("200"));
        var portfolio = ValuationPortfolio.FromTrades(
            [
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), inst1, new(ExactDecimal.Parse("1"), inst1.UnitQuantity.Specification))]),
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), inst2, new(ExactDecimal.Parse("1"), inst2.UnitQuantity.Specification))]),
            ],
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null));

        var connected = RiskEngine.PrepareConnected(
            ConnectedValuation.Prepare(ConnectedScenario.Base(plan, volatilityDynamics: VolSurfaceDynamics.StickyMoneynessModel), snap),
            ImmutableDictionary<CurveRequest, CurvePointKey>.Empty.Add(req, pt),
            [portfolio]);

        var policy = PortfolioRiskPreview.AccountingPricingPolicy with { FuturesOptions = FuturesOptionValuationPolicy.SurfaceBound };
        var part = new PortfolioValuation.MarketPartition(data, fixture.Frame, snap, connected, [PortfolioValuation.SwapMeasure],
            new(data.DefinitionRevision.RevisionId, plan.ManifestId, FuturesMarketBinding.Implementation, [], []), new(1, 1));
        var prepared = new PortfolioValuation.Prepared(fixture.Frame.Id, new("2040-01-10", null, fixture.Frame.At.ToString("O"), ctxId),
            policy, [part], [], [], []);

        var product = new VolSurfaceProductRef(RefCatalog, RefRevision, "nymex_on");
        var wholeTarget = new PortfolioVolSurfaceTarget(data.DefinitionRevision.RevisionId, product, surfaceId,
            Guid.NewGuid(), 1, Guid.NewGuid(), 1, VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein);
        var slice1Target = wholeTarget with { Slice = slice1 };
        var slice2Target = wholeTarget with { Slice = slice2 };

        var bumps = ImmutableArray.Create(
            new PortfolioVolSurfaceBump(wholeTarget, VolSurfaceShockDefault.Absolute, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.AbsoluteConvention),
            new PortfolioVolSurfaceBump(slice1Target, VolSurfaceShockDefault.Absolute, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.AbsoluteConvention),
            new PortfolioVolSurfaceBump(slice2Target, VolSurfaceShockDefault.Absolute, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.AbsoluteConvention),
            new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("0.05"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "b" },
            new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("0.05"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "c" }
        );
        var slice1LevelABump = new PortfolioVolSurfaceBump(slice1Target, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "a" };

        var result = PortfolioValuation.Calculate(prepared, [], [], bumps, [], RiskDetail.Holdings, default);
        var byId = result.VolatilityRisk.ToDictionary(r => r.Factor);
        var wholeVega = byId[bumps[0].Id].Sensitivity.Value;
        var s1Vega = byId[bumps[1].Id].Sensitivity.Value;
        var s2Vega = byId[bumps[2].Id].Sensitivity.Value;
        var slopeB = byId[bumps[3].Id].Sensitivity;
        var curvC = byId[bumps[4].Id].Sensitivity;

        // Distinct scopes: whole-surface parallel abs + slice1 level 'a' is non-collinear and succeeds!
        var distinctScopeRun = PortfolioValuation.Calculate(prepared, [], [], [bumps[0], slice1LevelABump], [], RiskDetail.Books, default);
        var s1LevelA = distinctScopeRun.VolatilityRisk.Single(r => r.Factor == slice1LevelABump.Id).Sensitivity.Value;

        // Linear-in-vol probe: whole-surface parallel vega == slice1 + slice2, and slice1 quadratic level 'a' == slice1 parallel vega!
        if (wholeVega != s1Vega.Add(s2Vega))
            throw new Exception($"Per-slice vegas did not sum to whole-surface vega: {s1Vega} + {s2Vega} != {wholeVega}");
        if (s1LevelA != s1Vega)
            throw new Exception($"Slice 1 level 'a' vega ({s1LevelA}) must equal slice 1 parallel absolute vega ({s1Vega})");
        if (slopeB.Measure != "vegaSlope" || slopeB.FactorUnit != ScenarioFactorUnit.VolatilitySlope || slopeB.Value.Numerator == "0")
            throw new Exception($"Unexpected slope vega result: {slopeB}");
        if (curvC.Measure != "vegaCurvature" || curvC.FactorUnit != ScenarioFactorUnit.VolatilityCurvature || curvC.Value.Numerator == "0")
            throw new Exception($"Unexpected curvature vega result: {curvC}");

        // Collinearity refusal on same scope: [whole parallel abs, whole a] AND [slice1 parallel abs, slice1 a].
        Reject("vol_surface_shock_collinear", () => PortfolioValuation.Calculate(prepared, [], [],
            [bumps[0], new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "a" }],
            [], RiskDetail.Books, default));
        Reject("vol_surface_shock_collinear", () => PortfolioValuation.Calculate(prepared, [], [],
            [bumps[1], slice1LevelABump], [], RiskDetail.Books, default));

        // Unknown parameter -> vol_model_param; out-of-range size -> risk_bump.
        Reject("vol_model_param", () => PortfolioValuation.Calculate(prepared, [], [],
            [new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("0.01"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "z" }],
            [], RiskDetail.Books, default));
        Reject("risk_bump", () => PortfolioValuation.Calculate(prepared, [], [],
            [new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("1"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "a" }],
            [], RiskDetail.Books, default));
        Reject("risk_bump", () => PortfolioValuation.Calculate(prepared, [], [],
            [new PortfolioVolSurfaceBump(wholeTarget, ConnectedVolatilityBump.ModelParameterBasis, ExactDecimal.Parse("10"), ConnectedVolatilityBump.ModelParameterConvention) { Parameter = "b" }],
            [], RiskDetail.Books, default));

        // Stress layer validation (valid per-slice 'b' stress succeeds; negative-vol 'a' stress refuses synchronously in ValidateStressLayers!).
        var okStress = ImmutableArray.Create(new PortfolioVolSurfaceShift(slice1Target, ExactDecimal.Parse("0.05"), VolatilityShift.ModelParameterAdditive) { Parameter = "b" });
        PortfolioRiskPreview.ValidateStressLayers(prepared, [], okStress, default);
        var stressedRun = PortfolioValuation.Calculate(prepared, [], [], [bumps[1]], okStress, RiskDetail.Books, default);
        if (stressedRun.Totals.Single().Value == result.Totals.Single().Value)
            throw new Exception("Model-parameter 'b' stress layer must change base PV for non-ATM option.");

        var badStress = ImmutableArray.Create(new PortfolioVolSurfaceShift(slice1Target, ExactDecimal.Parse("-0.5"), VolatilityShift.ModelParameterAdditive) { Parameter = "a" });
        Reject("scenario_volatility", () => PortfolioRiskPreview.ValidateStressLayers(prepared, [], badStress, default));

        Console.WriteLine("PASS PortfolioValuation.Calculate & ValidateStressLayers verify per-slice additivity, model-parameter vegas, collinearity, and stress validation");
    }

    private sealed class Visible : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey curve, ResolvedCalculationContext context) => throw new NotSupportedException();
        public void RequireVisible(CurveKey curve, ResolvedCalculationContext context) { }
    }

    // Linear-in-volatility probe (PV = weight * sigma) for exact analytical verification of slice additivity and smile parameter vegas.
    private sealed record VolProbeInstrument : ApiSidedProbe
    {
        public override bool SupportsQuantityScaling => true;
        private readonly CurveRequest dependency;
        private readonly VolatilityInput volatility;
        public override ReferenceKey Currency { get; }
        public override Quantity UnitQuantity { get; }
        public VolProbeInstrument(CurveRequest dependency, PriceUnit unit, VolatilityInput volatility, ExactDecimal weight)
            : base(Guid.NewGuid(), unit.Currency, unit.Quantity, [dependency],
                context =>
                {
                    var r = context.Inputs.Volatility(volatility.Id);
                    return ExactMoney.Parse($"{r.Numerator.ToString(CultureInfo.InvariantCulture)}/{r.Denominator.ToString(CultureInfo.InvariantCulture)}", unit.Currency).Scale(weight);
                },
                "synthetic_vol_probe_v1")
        {
            this.dependency = dependency;
            this.volatility = volatility;
            Currency = unit.Currency;
            UnitQuantity = new(ExactDecimal.Parse("1"), unit.Quantity);
        }
        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_vol_probe_v1", [dependency], UnitQuantity.Specification, Currency)
            {
                Time = ValuationTimeDependency.Independent,
                Volatility = [volatility],
            };
    }

    private static void Reject(string code, Action action)
    {
        try { action(); }
        catch (MarketDataException error) when (error.Code == code) { return; }
        throw new Exception($"Expected MarketDataException '{code}'.");
    }
}
