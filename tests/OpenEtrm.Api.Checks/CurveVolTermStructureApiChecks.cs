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

// Increment 8A (D512 / D537) API-layer contract checks without a database:
// - CurveVolShockDefaultStore & CurveVolSurfaceBindingStore refusal code mappings,
// - Wire byte-identity for pre-0489 payloads + curve_vol / bucketMonth / SurfaceVolatility / VolatilityBump round-trip,
// - PortfolioValuation.Calculate monthly bucket vega additivity + relative vega on curve_vol term structures,
// - VolatilityShockResolver refusals (curve_vol_surface_bound_target, model_parameter on curve_vol, unheld bucket,
//   mixed held-IV listed-option product conflict),
// - Joint Derivatives (Vanna, Volga, pure-vol Cross-volga, overlapping-pair refusal, half-nominal-double bounds)
//   and Joint Named Scenarios with SurfaceVolatility shifts + synchronous non-positive refusal,
// - RiskJobs.RequireCurveVolSurfaceBindings & lifted RequireVolSurfaceBindings replay checks.
internal static class CurveVolTermStructureApiChecks
{
    private static readonly Guid RefCatalog = Guid.Parse("00000000-0000-0000-0000-00000000d536");
    private static readonly Guid RefRevision = Guid.Parse("00000000-0000-0000-0000-00000000d535");
    private static readonly DateOnly June = new(2026, 6, 1);
    private static readonly DateOnly July = new(2026, 7, 1);
    private static readonly DateTimeOffset Expiry1 = DateTimeOffset.Parse("2026-05-26T19:30:00Z", CultureInfo.InvariantCulture);

    internal static void Run()
    {
        RefusalMappings();
        WireContractAndByteIdentity();
        HeatRateSourcePolicyContract();
        CurveVolBucketVegasAndResolverRefusals();
        JointVannaVolgaAndSurfaceVolatilityScenarios();
        ReplayPinGuards();
        Console.WriteLine("Curve volatility term-structure API checks passed.");
    }

    private static void RefusalMappings()
    {
        var defaultCodes = new[]
        {
            "curve_vol_shock_default_denied",
            "curve_vol_shock_default_stale",
            "curve_vol_shock_default_request_conflict",
            "curve_vol_shock_default_publication",
            "curve_vol_shock_default_time",
            "curve_vol_shock_default_source",
            "curve_vol_shock_default_context",
            "curve_vol_shock_default_input",
            "curve_vol_shock_owner",
        };
        foreach (var code in defaultCodes)
        {
            if (string.IsNullOrWhiteSpace(CurveVolShockDefaultStore.Refusal(code)))
                throw new Exception($"Missing CurveVolShockDefaultStore.Refusal for '{code}'.");
        }

        var bindingCodes = new[]
        {
            "curve_vol_surface_binding_denied",
            "curve_vol_surface_binding_missing",
            "curve_vol_surface_binding_stale",
            "curve_vol_surface_binding_request_conflict",
            "curve_vol_surface_binding_time",
            "curve_vol_surface_binding_source",
            "curve_vol_surface_binding_context",
            "curve_vol_surface_binding_input",
            "curve_vol_binding_owner",
            "curve_vol_surface_bound_target",
            "vol_surface_slice_missing",
            "vol_surface_slice_ambiguous",
            "vol_surface_atm_unfitted",
            "vol_surface_atm_nonpositive",
        };
        foreach (var code in bindingCodes)
        {
            if (!CurveVolSurfaceBindingStore.RefusalCode(code) || string.IsNullOrWhiteSpace(CurveVolSurfaceBindingStore.Refusal(code)))
                throw new Exception($"Missing CurveVolSurfaceBindingStore refusal mapping for '{code}'.");
        }
        Console.WriteLine("PASS CurveVolShockDefaultStore and CurveVolSurfaceBindingStore map all Increment 8A refusal codes");
    }

    private static void WireContractAndByteIdentity()
    {
        var catalog = Guid.NewGuid();
        var defRev = Guid.NewGuid();
        var product = new VolSurfaceProductRef(RefCatalog, RefRevision, "nymex_on");
        var plainTarget = new VolSurfaceShockTargetRequest(defRev, product);
        var plainTargetJson = JsonSerializer.Serialize(plainTarget, RiskJobs.Json);
        foreach (var forbidden in new[] { "kind", "curve", "bucketMonth", "slice" })
        {
            if (plainTargetJson.Contains($"\"{forbidden}\"", StringComparison.Ordinal))
                throw new Exception($"Pre-0489 VolSurfaceShockTargetRequest must omit null '{forbidden}': {plainTargetJson}");
        }

        var pin = new RetainedVolSurfaceBinding(defRev, product, Guid.NewGuid(), 1, Guid.NewGuid(), 1, Guid.NewGuid(),
            VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein);
        var plainPortfolioShift = new PortfolioVolSurfaceShift(PortfolioVolSurfaceTarget.FromPin(pin), ExactDecimal.Parse("0.02"), VolatilityShift.ParentAdditive);
        var plainShiftJson = JsonSerializer.Serialize(plainPortfolioShift, RiskJobs.Json);
        foreach (var forbidden in new[] { "kind", "curve", "bucketMonth", "slice", "parameter" })
        {
            if (plainShiftJson.Contains($"\"{forbidden}\"", StringComparison.Ordinal))
                throw new Exception($"Pre-0489 PortfolioVolSurfaceShift must omit null '{forbidden}': {plainShiftJson}");
        }

        var curveWhole = PortfolioVolSurfaceTarget.FromCurve(catalog, defRev, "nymex_ng");
        var curveJune = PortfolioVolSurfaceTarget.FromCurve(catalog, defRev, "nymex_ng", June);
        if (curveWhole.Id != $"curve_vol:{defRev:D}:nymex_ng" || curveJune.Id != $"curve_vol:{defRev:D}:nymex_ng:2026-06")
            throw new Exception($"Unexpected curve_vol target ids: {curveWhole.Id} / {curveJune.Id}");
        var rtWhole = JsonSerializer.Deserialize<VolSurfaceShockTargetRequest>(JsonSerializer.Serialize(curveWhole.Request, RiskJobs.Json), RiskJobs.Json)!;
        var rtJune = JsonSerializer.Deserialize<VolSurfaceShockTargetRequest>(JsonSerializer.Serialize(curveJune.Request, RiskJobs.Json), RiskJobs.Json)!;
        if (rtWhole.Kind != "curve_vol" || rtWhole.Curve != "nymex_ng" || rtWhole.BucketMonth is not null)
            throw new Exception($"Whole curve_vol target round-trip failed: {rtWhole}");
        if (rtJune.Kind != "curve_vol" || rtJune.Curve != "nymex_ng" || rtJune.BucketMonth != "2026-06")
            throw new Exception($"Monthly bucket curve_vol target round-trip failed: {rtJune}");

        var plainScenario = new PortfolioScenarioRequest("s1", "Base shift", []);
        var plainScenarioJson = JsonSerializer.Serialize(plainScenario, RiskJobs.Json);
        if (plainScenarioJson.Contains("surfaceVolatility", StringComparison.Ordinal))
            throw new Exception($"Pre-0489 PortfolioScenarioRequest must omit default surfaceVolatility: {plainScenarioJson}");

        var tol = new RiskToleranceRequest("0.01", "0.01");
        var volAxis = new PortfolioSensitivityAxisRequest("v_ng", null, tol, tol,
            new VolSurfaceBumpRequest(curveJune.Request, VolSurfaceShockDefault.Absolute, "0.01", ConnectedVolatilityBump.AbsoluteConvention));
        var volAxisJson = JsonSerializer.Serialize(volAxis, RiskJobs.Json);
        if (volAxisJson.Contains("\"bump\"", StringComparison.Ordinal) || !volAxisJson.Contains("\"volatilityBump\"", StringComparison.Ordinal))
            throw new Exception($"Volatility PortfolioSensitivityAxisRequest JSON shape mismatch: {volAxisJson}");

        Console.WriteLine("PASS Increment 8A wire payloads preserve pre-0489 byte identity and round-trip curve_vol/joint contracts");
    }

    private static void HeatRateSourcePolicyContract()
    {
        var legacy=RiskPricingPolicies.Base;
        var oldJson=JsonSerializer.Serialize(legacy,RiskJobs.Json);
        if(oldJson.Contains("heatRateCalls",StringComparison.Ordinal))throw new Exception("The published policy shape changed.");
        var stated=JsonNode.Parse(oldJson)!.AsObject();
        stated["heatRateCalls"]=new JsonObject{["version"]="heat_rate_call_mark_source_v1",["source"]="curve_marks_log_return_held_v1"};
        var unified=JsonSerializer.Deserialize<PortfolioValuationPolicy>(stated.ToJsonString(),RiskJobs.Json)!;
        PortfolioValuation.ValidatePolicy(unified);
        var choices=RiskPricingPolicies.Choices(true,true);
        if(!choices.Any(c=>RiskPricingPolicies.Same(c.PricingPolicy,unified)))
            throw new Exception("Risk does not offer the explicitly selected unified heat-rate source.");
        var chosen=RiskPricingPolicies.Resolve(unified,true,null);
        if(!RiskPricingPolicies.Same(chosen,unified))throw new Exception("Risk changed the stated heat-rate source.");
        stated["heatRateCalls"]!["source"]="unknown";
        var invalid=JsonSerializer.Deserialize<PortfolioValuationPolicy>(stated.ToJsonString(),RiskJobs.Json)!;
        try{PortfolioValuation.ValidatePolicy(invalid);throw new Exception("An unknown heat-rate source was admitted.");}
        catch(MarketDataException error)when(error.Code=="portfolio_policy"){}
        stated["heatRateCalls"]=null;
        var explicitNull=JsonSerializer.Deserialize<PortfolioValuationPolicy>(stated.ToJsonString(),RiskJobs.Json)!;
        try{RiskPricingPolicies.Resolve(explicitNull,true,null);throw new Exception("An explicitly null heat-rate policy was admitted.");}
        catch(MarketDataException error)when(error.Code=="portfolio_policy"){}
        foreach(var malformed in new[]{"{}","{\"version\":\"heat_rate_call_mark_source_v1\"}","{\"source\":\"curve_marks_log_return_held_v1\"}",
            "{\"version\":null,\"source\":\"curve_marks_log_return_held_v1\"}","{\"version\":\"heat_rate_call_mark_source_v1\",\"source\":null}",
            "{\"version\":\"heat_rate_call_mark_source_v1\",\"source\":\"curve_marks_log_return_held_v1\",\"extra\":1}"})
        {
            stated["heatRateCalls"]=JsonNode.Parse(malformed);
            try
            {
                var candidate=JsonSerializer.Deserialize<PortfolioValuationPolicy>(stated.ToJsonString(),RiskJobs.Json)!;
                RiskPricingPolicies.Resolve(candidate,true,null);
                throw new Exception("A malformed heat-rate policy was admitted: "+malformed);
            }
            catch(JsonException){}
            catch(MarketDataException error)when(error.Code=="portfolio_policy"){}
        }
        Console.WriteLine("PASS legacy policy shape and explicit heat-rate mark source selection");
    }

    private static (PreviewManifest Manifest, PreviewData Data, InputFrame Frame, MarketSnapshot Snap, CurveRequest Req, CurvePointKey Pt, ConnectedCurvePlan Plan, Guid CatalogId, Guid BookId) BuildBaseFixture()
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
        var resolved = new ResolvedCalculationContext(ctxId, "synthetic-cv-api", snap.ValuationAt, snap.Knowledge!.KnownAt, snap.ValuationAt, snap.MarketCutoff);
        var req = new CurveRequest(new(data.DefinitionRevision, "future"), data.Contracts[0].Key);
        var exp = data.Model.Compile(snap, [req], false, resolved);
        var pt = exp.Points[(req, InputUse.Variable)];
        var plan = ConnectedCurves.Compile(exp.Definitions, [pt], resolved, new Visible());
        return (fixture.Manifest, data, fixture.Frame, snap, req, pt, plan, fixture.Manifest.CatalogId, Guid.NewGuid());
    }

    private static void CurveVolBucketVegasAndResolverRefusals()
    {
        var (manifest, data, frame, snap, req, pt, plan, catalogId, bookId) = BuildBaseFixture();
        var defRevId = data.DefinitionRevision.RevisionId;
        var unit = plan.Points[pt].Unit;
        var targetId = CurveVolatilityTermStructures.TargetId(catalogId, defRevId, "future");

        var volJune = new VolatilityInput(Guid.NewGuid(), "0.3", VolatilityInput.Annualized)
        {
            SurfaceId = targetId,
            BucketMonth = June,
            SourceKind = VolatilityInput.CurveTermStructureSource,
        };
        var volJuly = new VolatilityInput(Guid.NewGuid(), "0.4", VolatilityInput.Annualized)
        {
            SurfaceId = targetId,
            BucketMonth = July,
            SourceKind = VolatilityInput.CurveTermStructureSource,
        };

        var instJune = new NonlinearVolProbeInstrument(req, unit, volJune, ExactDecimal.Parse("100"), ExactDecimal.Parse("0"));
        var instJuly = new NonlinearVolProbeInstrument(req, unit, volJuly, ExactDecimal.Parse("250"), ExactDecimal.Parse("0"));
        var portfolio = ValuationPortfolio.FromTrades(
            [
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), instJune, new(ExactDecimal.Parse("1"), instJune.UnitQuantity.Specification))]),
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), instJuly, new(ExactDecimal.Parse("1"), instJuly.UnitQuantity.Specification))]),
            ],
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null));

        var connected = RiskEngine.PrepareConnected(
            ConnectedValuation.Prepare(ConnectedScenario.Base(plan), snap),
            ImmutableDictionary<CurveRequest, CurvePointKey>.Empty.Add(req, pt),
            [portfolio]);

        var part = new PortfolioValuation.MarketPartition(data, frame, snap, connected, [PortfolioValuation.SwapMeasure],
            new(defRevId, plan.ManifestId, FuturesMarketBinding.Implementation, [], []), new(1, 1));
        var prepared = new PortfolioValuation.Prepared(frame.Id, new("2040-01-10", null, frame.At.ToString("O"), snap.Knowledge!.ContextId),
            PortfolioRiskPreview.AccountingPricingPolicy, [part], [], [], []);

        var resolver = new PortfolioRiskPreview.VolatilityShockResolver(catalogId, prepared);
        var wholeTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future");
        var juneTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future", June);
        var julyTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future", July);

        var bumps = ImmutableArray.Create(
            resolver.ResolveBump(new(wholeTarget.Request, VolSurfaceShockDefault.Absolute, "0.01", ConnectedVolatilityBump.AbsoluteConvention)),
            resolver.ResolveBump(new(juneTarget.Request, VolSurfaceShockDefault.Absolute, "0.01", ConnectedVolatilityBump.AbsoluteConvention)),
            resolver.ResolveBump(new(julyTarget.Request, VolSurfaceShockDefault.Absolute, "0.01", ConnectedVolatilityBump.AbsoluteConvention)),
            resolver.ResolveBump(new(wholeTarget.Request, VolSurfaceShockDefault.Relative, "0.05", ConnectedVolatilityBump.RelativeConvention))
        );
        var run = PortfolioValuation.Calculate(prepared, [], [], bumps, [], RiskDetail.Holdings, default);
        var compiled=new VolSurfaceBumpRequest(wholeTarget.Request,VolSurfaceShockDefault.Absolute,"0.01",ConnectedVolatilityBump.AbsoluteConvention);
        var policy=new VolSurfaceShockDefault(VolSurfaceShockDefault.Absolute,"0.01"){Stability=new("0.12","0.23")};
        var curveSettings=new CurveVolShockDefaultRevision(Guid.NewGuid(),new(catalogId,defRevId,"future"),1,null,policy,null,frame.At,"Synthetic curve settings");
        var settingsReceipt=new VolatilityRiskSettingsReceipt(compiled with{Size="",Settings=new(VolatilityRiskSettingsSelection.Version1,"configured")},
            compiled,bumps[0].Id,[..resolver.TouchedInputIds(wholeTarget).Order()],curveSettings,null,policy.Stability);
        VolatilityRiskSettings.Validate(catalogId,resolver,bumps[0],settingsReceipt);
        if(settingsReceipt.InputIds.Length!=2)throw new Exception("A parallel curve-volatility group must retain two distinct monthly inputs exactly once.");
        Reject("risk_settings_receipt",()=>VolatilityRiskSettings.Validate(catalogId,resolver,bumps[0],settingsReceipt with{
            CurveSource=curveSettings with{Owner=new(catalogId,Guid.NewGuid(),"future")}}));
        Reject("risk_settings_receipt",()=>VolatilityRiskSettings.Validate(catalogId,resolver,bumps[0],settingsReceipt with{
            CurveSource=null,SurfaceSource=new(Guid.NewGuid(),new(catalogId,Guid.NewGuid(),1),1,null,policy,null,frame.At,"Synthetic listed source")}));
        Reject("risk_settings_receipt",()=>VolatilityRiskSettings.Validate(catalogId,resolver,bumps[0],settingsReceipt with{
            InputIds=settingsReceipt.InputIds.Add(settingsReceipt.InputIds[0])}));
        Console.WriteLine("PASS configured monthly volatility receipts preserve exact family/definition ownership, relative stability and deduplicated parallel inputs");
        var byId = run.VolatilityRisk.ToDictionary(r => r.Factor);
        var wholeVega = byId[bumps[0].Id].Sensitivity.Value;
        var juneVega = byId[bumps[1].Id].Sensitivity.Value;
        var julyVega = byId[bumps[2].Id].Sensitivity.Value;
        var relVega = byId[bumps[3].Id].Sensitivity;

        if (wholeVega != juneVega.Add(julyVega))
            throw new Exception($"Monthly bucket vegas did not sum to whole-curve vega: {juneVega} + {julyVega} != {wholeVega}");
        // Relative vega per 1% relative move of linear PV = 100*0.3 + 250*0.4 = 130 => 1% of 130 = 1.3!
        if (relVega.Measure != "relativeVega" || relVega.Value != ExactMoney.Parse("13/10", unit.Currency))
            throw new Exception($"Unexpected curve_vol relative vega: {relVega}");

        // Refusals: model_parameter on curve_vol, unheld bucket month, bad month format.
        Reject("risk_bump", () => resolver.ResolveBump(new(wholeTarget.Request, ConnectedVolatilityBump.ModelParameterBasis, "0.01", ConnectedVolatilityBump.ModelParameterConvention, "a")));
        Reject("risk_stress", () => resolver.ResolveShift(new(wholeTarget.Request, "0.01", VolatilityShift.ModelParameterAdditive, "a")));
        Reject("risk_factor", () => resolver.ResolveTarget(new(defRevId, null, null, "curve_vol", "future", "2026-08")));
        Reject("risk_factor", () => resolver.ResolveTarget(new(defRevId, null, null, "curve_vol", "future", "2026-13")));

        // ATM-bound curve refusal: curve_vol_surface_bound_target on direct curve_vol shock, while listed-surface target succeeds with 0 listed options!
        var product = new VolSurfaceProductRef(data.ReferenceRevision.CatalogId, data.ReferenceRevision.RevisionId, "nymex_on");
        var surfaceId = Guid.NewGuid();
        var atmBinding = new RetainedCurveVolSurfaceBinding(defRevId, "future", Guid.NewGuid(), 1,
            CurveVolatilityTermStructures.ListedSurfaceAtmMode, product,
            CurveVolatilityTermStructures.AtmForwardCoordinateRule, CurveVolatilityTermStructures.ExactDeliveryMonthSliceRule);
        var surfPin = new RetainedVolSurfaceBinding(defRevId, product, Guid.NewGuid(), 1, Guid.NewGuid(), 1, surfaceId,
            VolModels.QuadraticLogMoneyness, OptionNumericalPolicies.CoxRossRubinstein);
        var atmPrepared = prepared with
        {
            CurveVolSurfaceBindings = [atmBinding],
            VolSurfaceBindings = [surfPin],
        };
        var atmResolver = new PortfolioRiskPreview.VolatilityShockResolver(catalogId, atmPrepared);
        Reject("curve_vol_surface_bound_target", () => atmResolver.ResolveTarget(wholeTarget.Request));
        var resolvedSurf = atmResolver.ResolveTarget(new(defRevId, product));
        if (resolvedSurf.SurfaceRevisionId != surfaceId)
            throw new Exception($"ATM-bound surface target resolution mismatch: {resolvedSurf}");

        // Mixed held-IV conflict: if a held listed option on the same product uses option_implied_volatility_held_v1, shocking its surface refuses vol_surface_shock_policy!
        var mixedRefs = data.References.SetItem("futures_option_series",
            [JsonSerializer.SerializeToElement(new { code = "on_m26_c300", product_code = "nymex_on" })]);
        var mixedData = new PreviewData(manifest, data.Definitions, mixedRefs, data.Observations);
        var mixedPart = part with { Data = mixedData };
        var cal = new FuturesOptionCalibrationReceipt(Guid.NewGuid(), new(mixedData.ReferenceRevision, "on_m26_c300"),
            OptionNumericalPolicies.CoxRossRubinstein, FuturesOptionPricing.ScenarioPolicy,
            "3.0", "0.25", "1", "solved", "0.35", "0", 5, "3.0", "0");
        var mixedPrepared = atmPrepared with { Markets = [mixedPart], OptionCalibrations = [cal] };
        var mixedResolver = new PortfolioRiskPreview.VolatilityShockResolver(catalogId, mixedPrepared);
        Reject("vol_surface_shock_policy", () => mixedResolver.ResolveTarget(new(defRevId, product)));

        Console.WriteLine("PASS curve_vol bucket vegas sum to whole-curve vega and VolatilityShockResolver enforces all Increment 8A refusals");
    }

    private static void JointVannaVolgaAndSurfaceVolatilityScenarios()
    {
        var (_, data, frame, snap, req, pt, plan, catalogId, bookId) = BuildBaseFixture();
        var defRevId = data.DefinitionRevision.RevisionId;
        var unit = plan.Points[pt].Unit;
        var targetId = CurveVolatilityTermStructures.TargetId(catalogId, defRevId, "future");

        var volJune = new VolatilityInput(Guid.NewGuid(), "0.3", VolatilityInput.Annualized)
        {
            SurfaceId = targetId,
            BucketMonth = June,
            SourceKind = VolatilityInput.CurveTermStructureSource,
        };
        var volJuly = new VolatilityInput(Guid.NewGuid(), "0.4", VolatilityInput.Annualized)
        {
            SurfaceId = targetId,
            BucketMonth = July,
            SourceKind = VolatilityInput.CurveTermStructureSource,
        };

        // PV(F, sigma_june) = 1 * F * sigma_june + 50 * sigma_june^2 => d^2V/(dF dsigma) = 1 (Vanna), d^2V/dsigma^2 = 100 (Volga)!
        var instJune = new CrossPriceVolProbeInstrument(req, unit, volJune, ExactDecimal.Parse("1"), ExactDecimal.Parse("50"));
        var instJuly = new NonlinearVolProbeInstrument(req, unit, volJuly, ExactDecimal.Parse("100"), ExactDecimal.Parse("20"));
        var portfolio = ValuationPortfolio.FromTrades(
            [
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), instJune, new(ExactDecimal.Parse("1"), instJune.UnitQuantity.Specification))]),
                new(Guid.NewGuid(), bookId, [new(Guid.NewGuid(), instJuly, new(ExactDecimal.Parse("1"), instJuly.UnitQuantity.Specification))]),
            ],
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null));

        var connected = RiskEngine.PrepareConnected(
            ConnectedValuation.Prepare(ConnectedScenario.Base(plan), snap),
            ImmutableDictionary<CurveRequest, CurvePointKey>.Empty.Add(req, pt),
            [portfolio]);

        var part = new PortfolioValuation.MarketPartition(data, frame, snap, connected, [PortfolioValuation.SwapMeasure],
            new(defRevId, plan.ManifestId, FuturesMarketBinding.Implementation, [], []), new(1, 1));
        var prepared = new PortfolioValuation.Prepared(frame.Id, new("2040-01-10", null, frame.At.ToString("O"), snap.Knowledge!.ContextId),
            PortfolioRiskPreview.AccountingPricingPolicy, [part], [], [], []);

        var resolver = new PortfolioRiskPreview.VolatilityShockResolver(catalogId, prepared);
        var priceAxis = CurveRiskAxes.Catalog(prepared, default).First();
        var juneTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future", June);
        var julyTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future", July);
        var wholeTarget = PortfolioVolSurfaceTarget.FromCurve(catalogId, defRevId, "future");
        var tol = new RiskToleranceRequest("0.0001", "0.0001");

        // 1. Price x Volatility Joint Derivatives -> exact Vanna = 1, Volga = 100!
        var jointReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1, null,
            new PortfolioFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
                [
                    new("px", new(priceAxis.Request, "0.5", ConnectedRiskBump.Convention), tol, tol),
                    new("vol_jun", null, tol, tol, new(juneTarget.Request, VolSurfaceShockDefault.Absolute, "0.02", ConnectedVolatilityBump.AbsoluteConvention)),
                ],
                [new("vanna_jun", "px", "vol_jun", tol)]));
        var resolvedJoint = PortfolioJointRisk.Resolve(prepared, jointReq, resolver, default);
        var jointRun = PortfolioJointCalculation.Calculate(prepared, resolvedJoint, [], RiskDetail.Holdings, default);
        var vanna = jointRun.Derivatives.Single(d => d.Definition.Id == "vanna_jun").Totals.Single().Estimate;
        var volga = jointRun.Derivatives.Single(d => d.Definition.Id == "vol_jun" && d.Definition.Formula == RiskEngine.CentralGamma).Totals.Single().Estimate;
        if (!vanna.Stable || vanna.Nominal != ExactMoney.Parse("1", unit.Currency))
            throw new Exception($"Expected exact Vanna = 1, got {vanna}");
        if (!volga.Stable || volga.Nominal != ExactMoney.Parse("100", unit.Currency))
            throw new Exception($"Expected exact Volga = 100, got {volga}");

        // 2. Pure-volatility Joint Derivatives (0 price axes, 2 disjoint buckets + cross-volga = 0 since separable).
        var pureVolReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1, null,
            new PortfolioFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
                [
                    new("v_jun", null, tol, tol, new(juneTarget.Request, VolSurfaceShockDefault.Absolute, "0.02", ConnectedVolatilityBump.AbsoluteConvention)),
                    new("v_jul", null, tol, tol, new(julyTarget.Request, VolSurfaceShockDefault.Absolute, "0.02", ConnectedVolatilityBump.AbsoluteConvention)),
                ],
                [new("xvolga", "v_jun", "v_jul", tol)]));
        var resolvedPure = PortfolioJointRisk.Resolve(prepared, pureVolReq, resolver, default);
        var pureRun = PortfolioJointCalculation.Calculate(prepared, resolvedPure, [], RiskDetail.Books, default);
        var xvolga = pureRun.Derivatives.Single(d => d.Definition.Id == "xvolga").Totals.Single().Estimate;
        if (!xvolga.Stable || xvolga.Nominal.Numerator != "0")
            throw new Exception($"Expected separable Cross-volga = 0, got {xvolga}");

        // 3. Disjointness & bound refusals: overlapping whole-curve + bucket mixed pair, and size=0.5 (2*0.5 >= 1).
        var overlapReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1, null,
            new PortfolioFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
                [
                    new("v_all", null, tol, tol, new(wholeTarget.Request, VolSurfaceShockDefault.Absolute, "0.02", ConnectedVolatilityBump.AbsoluteConvention)),
                    new("v_jun", null, tol, tol, new(juneTarget.Request, VolSurfaceShockDefault.Absolute, "0.02", ConnectedVolatilityBump.AbsoluteConvention)),
                ],
                [new("bad_overlap", "v_all", "v_jun", tol)]));
        Reject("risk_joint_contract", () => PortfolioJointRisk.Resolve(prepared, overlapReq, resolver, default));

        var tooWideReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1, null,
            new PortfolioFiniteDifferenceRequest(ConnectedFiniteDifferenceRequest.HalfNominalDouble,
                [new("v_wide", null, tol, tol, new(juneTarget.Request, VolSurfaceShockDefault.Absolute, "0.5", ConnectedVolatilityBump.AbsoluteConvention))],
                []));
        Reject("risk_joint_contract", () => PortfolioJointRisk.Resolve(prepared, tooWideReq, resolver, default));

        // 4. Joint Named Scenario with SurfaceVolatility shifts + synchronous non-positive refusal.
        var scenReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1,
            new PortfolioScenarioSetRequest("cv_stress_set", "1", ConnectedRiskScenarioSet.Independent,
                [
                    new("vol_up", "June vol +10pts", [], default,
                        [new(juneTarget.Request, "0.1", VolatilityShift.ParentAdditive)]),
                    new("px_and_vol", "Price +1 & July vol +20%",
                        [new(priceAxis.Request, "1", CurveShift.ParentAdditive)], default,
                        [new(julyTarget.Request, "0.2", VolatilityShift.ParentMultiplicative)]),
                ]),
            null);
        var resolvedScen = PortfolioJointRisk.Resolve(prepared, scenReq, resolver, default);
        var scenRun = PortfolioJointCalculation.Calculate(prepared, resolvedScen, [], RiskDetail.Books, default);
        if (scenRun.Samples.Length != 2 || scenRun.Samples[0].Totals.Single().Values.Pnl.Numerator == "0" || scenRun.Samples[1].Totals.Single().Values.Pnl.Numerator == "0")
            throw new Exception($"Expected nonzero P&L on SurfaceVolatility joint scenarios: {scenRun.Samples}");

        var badScenReq = new PortfolioJointRiskRequest(PortfolioJointRiskRequest.Version1,
            new PortfolioScenarioSetRequest("bad_set", "1", ConnectedRiskScenarioSet.Independent,
                [new("neg_vol", "Negative vol", [], default, [new(juneTarget.Request, "-0.5", VolatilityShift.ParentAdditive)])]),
            null);
        Reject("scenario_volatility", () => PortfolioJointRisk.Resolve(prepared, badScenReq, resolver, default));

        Console.WriteLine("PASS Joint Risk calculates exact Vanna/Volga/Cross-volga and SurfaceVolatility scenarios with strict disjointness & positivity guards");
    }

    private static void ReplayPinGuards()
    {
        var defRev = Guid.NewGuid();
        var binding = new RetainedCurveVolSurfaceBinding(defRev, "nymex_ng", Guid.NewGuid(), 1,
            CurveVolatilityTermStructures.DirectCurveMarksMode, null, null, null);
        var node = JsonSerializer.SerializeToNode(ImmutableArray.Create(binding), RiskJobs.Json);
        RiskJobs.RequireCurveVolSurfaceBindings(node, [binding]);
        RiskJobs.RequireCurveVolSurfaceBindings(null, []);
        Reject("risk_job_input", () => RiskJobs.RequireCurveVolSurfaceBindings(node, []));
        Reject("risk_job_input", () => RiskJobs.RequireCurveVolSurfaceBindings(null, [binding]));
        Reject("risk_job_input", () => RiskJobs.RequireCurveVolSurfaceBindings(node, [binding with { BindingRevision = 2 }]));
        Reject("risk_job_input", () => RiskJobs.RequireVolSurfaceBindings(false, JsonSerializer.SerializeToNode(ImmutableArray<RetainedVolSurfaceBinding>.Empty, RiskJobs.Json), []));
        // Low #12 regression: omitting required Context fails JSON deserialization cleanly instead of throwing NullReferenceException at runtime.
        foreach (var badJson in new[]
        {
            """{"asOf":"2026-10-16T16:00:00Z","owners":[]}""",
            """{"asOf":"2026-10-16T16:00:00Z","owner":{"catalogId":"00000000-0000-0000-0000-000000000001","definitionRevisionId":"00000000-0000-0000-0000-000000000002","curveCode":"nymex_ng"},"offset":0,"limit":10}""",
        })
        {
            var threw = false;
            try
            {
                if (badJson.Contains("owners"))
                    _ = JsonSerializer.Deserialize<CurveVolShockDefaultReadRequest>(badJson, RiskJobs.Json);
                else
                    _ = JsonSerializer.Deserialize<CurveVolSurfaceBindingHistoryRequest>(badJson, RiskJobs.Json);
            }
            catch (JsonException) { threw = true; }
            if (!threw) throw new Exception($"Expected JsonException for missing required Context: {badJson}");
        }
        Console.WriteLine("PASS RiskJobs.RequireCurveVolSurfaceBindings, lifted RequireVolSurfaceBindings, and required governance Context guards");
    }

    private sealed class Visible : ICurveBindingResolver
    {
        public CurveKey Resolve(LogicalCurveKey curve, ResolvedCalculationContext context) => throw new NotSupportedException();
        public void RequireVisible(CurveKey curve, ResolvedCalculationContext context) { }
    }

    // PV = linear * sigma + quad * sigma^2
    private sealed record NonlinearVolProbeInstrument : ApiSidedProbe
    {
        public override bool SupportsQuantityScaling => true;
        private readonly CurveRequest dependency;
        private readonly VolatilityInput volatility;
        public override ReferenceKey Currency { get; }
        public override Quantity UnitQuantity { get; }
        public NonlinearVolProbeInstrument(CurveRequest dependency, PriceUnit unit, VolatilityInput volatility, ExactDecimal linear, ExactDecimal quad)
            : base(Guid.NewGuid(), unit.Currency, unit.Quantity, [dependency],
                context =>
                {
                    var s = context.Inputs.Volatility(volatility.Id);
                    var term1 = ExactMoney.Parse($"{s.Numerator.ToString(CultureInfo.InvariantCulture)}/{s.Denominator.ToString(CultureInfo.InvariantCulture)}", unit.Currency).Scale(linear);
                    if (quad == default) return term1;
                    var s2 = s * s;
                    var term2 = ExactMoney.Parse($"{s2.Numerator.ToString(CultureInfo.InvariantCulture)}/{s2.Denominator.ToString(CultureInfo.InvariantCulture)}", unit.Currency).Scale(quad);
                    return term1.Add(term2);
                },
                "synthetic_curve_vol_probe_v1")
        {
            this.dependency = dependency;
            this.volatility = volatility;
            Currency = unit.Currency;
            UnitQuantity = new(ExactDecimal.Parse("1"), unit.Quantity);
        }
        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_curve_vol_probe_v1", [dependency], UnitQuantity.Specification, Currency)
            {
                Time = ValuationTimeDependency.Independent,
                Volatility = [volatility],
            };
    }

    // PV = cross * F * sigma + quad * sigma^2 (for exact analytical Vanna = cross, Volga = 2 * quad).
    private sealed record CrossPriceVolProbeInstrument : ApiSidedProbe
    {
        public override bool SupportsQuantityScaling => true;
        private readonly CurveRequest dependency;
        private readonly VolatilityInput volatility;
        public override ReferenceKey Currency { get; }
        public override Quantity UnitQuantity { get; }
        public CrossPriceVolProbeInstrument(CurveRequest dependency, PriceUnit unit, VolatilityInput volatility, ExactDecimal cross, ExactDecimal quad)
            : base(Guid.NewGuid(), unit.Currency, unit.Quantity, [dependency],
                context =>
                {
                    var f = context.Inputs.Price(dependency).Value;
                    var s = context.Inputs.Volatility(volatility.Id);
                    SignedRatio.TryParse(f.ToString(), out var fr);
                    var fs = fr * s;
                    var term1 = ExactMoney.Parse($"{fs.Numerator.ToString(CultureInfo.InvariantCulture)}/{fs.Denominator.ToString(CultureInfo.InvariantCulture)}", unit.Currency).Scale(cross);
                    var s2 = s * s;
                    var term2 = ExactMoney.Parse($"{s2.Numerator.ToString(CultureInfo.InvariantCulture)}/{s2.Denominator.ToString(CultureInfo.InvariantCulture)}", unit.Currency).Scale(quad);
                    return term1.Add(term2);
                },
                "synthetic_vanna_volga_probe_v1")
        {
            this.dependency = dependency;
            this.volatility = volatility;
            Currency = unit.Currency;
            UnitQuantity = new(ExactDecimal.Parse("1"), unit.Quantity);
        }
        public override UnitPricingContract Declare(UnitValuationContext context) =>
            new(Id, "synthetic_vanna_volga_probe_v1", [dependency], UnitQuantity.Specification, Currency)
            {
                Time = ValuationTimeDependency.Independent,
                Volatility = [volatility],
            };
    }

    private static void Reject(string expectedCode, Action action)
    {
        try
        {
            action();
            throw new Exception($"Expected MarketDataException('{expectedCode}'), but call succeeded.");
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { }
    }
}
