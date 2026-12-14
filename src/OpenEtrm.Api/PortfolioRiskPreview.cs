using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Fx;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Rates;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FxBumpRequest(
    [property:JsonRequired] string BaseCurrency,
    [property:JsonRequired] string QuoteCurrency,
    [property:JsonRequired] string Size,
    [property:JsonRequired] string Convention,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? ValueDate=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? SourceCode=null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceSliceRequest(
    [property:JsonRequired] DateTimeOffset ExpiryAt,
    [property:JsonRequired] string UnderlyingCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceShockTargetRequest(
    [property:JsonRequired] Guid DefinitionRevisionId,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] VolSurfaceProductRef? Product=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] VolSurfaceSliceRequest? Slice=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Kind=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Curve=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? BucketMonth=null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceBumpRequest(
    [property:JsonRequired] VolSurfaceShockTargetRequest Target,
    [property:JsonRequired] string Basis,
    [property:JsonRequired] string Size,
    [property:JsonRequired] string Convention,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Parameter=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] VolatilityRiskSettingsSelection? Settings=null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VolSurfaceShiftRequest(
    [property:JsonRequired] VolSurfaceShockTargetRequest Target,
    [property:JsonRequired] string Size,
    [property:JsonRequired] string Convention,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Parameter=null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioRiskRequest(FuturesReadRequest Context,ImmutableArray<Guid> BookIds,ImmutableArray<Guid> PortfolioIds,
    ImmutableArray<CurveBumpRequest> Bumps,string? Convention,string? NumericalPolicy,PortfolioValuationPolicy PricingPolicy,
    string? Detail=null,ImmutableArray<CurveShiftRequest> Stress=default,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<Guid>? TradeIds=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PortfolioJointRiskRequest? Joint=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PortfolioParametricRequest? Parametric=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PortfolioHistoricalRequest? Historical=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PortfolioMonteCarloRequest? MonteCarlo=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] PortfolioEconomicRiskRequest? Economic=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<VolSurfaceBumpRequest>? VolatilityBumps=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<VolSurfaceShiftRequest>? VolatilityStress=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? VolatilityDynamics=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CurveRiskSettingsSelection? PriceSettings=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FxReportingSelection? ReportingFx=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<FxBumpRequest>? FxBumps=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] FxValuationSelection? FxValuation=null);

// Transport and presentation over the shared instrument valuation operation.
// Instrument materialization and pricing remain outside this report adapter.
public sealed partial class PortfolioRiskPreview(PreviewDatabase database)
{
    public const string Convention="portfolio_instrument_repricing_v1";
    // The most bumps one request takes: a holdings-detail result prices every position under each bump, a books-detail result keeps only book totals.
    public const int MaxHoldingsBumps=16,MaxBooksBumps=4096,MaxStress=16,MaxFxBumps=64;
    public static object Limits=>new{maxHoldingsBumps=MaxHoldingsBumps,maxBooksBumps=MaxBooksBumps,maxStress=MaxStress,maxParts=RiskJobRun.MaxParts,maxFxBumps=MaxFxBumps};
    private static readonly AmountFormat Display=new(12,CashTieRule.ToEven,false,true);
    private static PortfolioValuationPolicy PricingPolicy=>new(CurveModel.NumericalPolicy,RiskEngine.ExactNumericalPolicy,
        FuturesRisk.Implementation,SwapStore.Convention,RateCurveMath.Policy,DiscountInterpolation.Policy,QuoteBump.Convention,"trading_tick",1,"estimate_until_actual_v1",
        FuturesOptionValuationPolicy.Release2);
    internal static PortfolioValuationPolicy AccountingPricingPolicy=>PricingPolicy;
    // Whether a retained report was calculated under exact rational portfolio repricing
    // (preserving compatibility with pre-0524 summaries that omitted numericalPolicy).
    internal static bool IsExactRationalReport(JsonObject value) =>
        value["binary64Receipt"] is null
        && value["numericalPolicy"]?.GetValue<string>() is null or RiskEngine.ExactNumericalPolicy;
    // Whether a retained run was valued under the pricing policy the catalog states now. A page opens a retained run as a
    // scope's current report only then. A result that states no pricing policy or uses a non-exact numerical policy is not.
    internal static bool UnderStatedPricingPolicy(JsonNode? result,PortfolioValuationPolicy? selected=null)=>
        result is JsonObject value&&IsExactRationalReport(value)&&value["inputs"] is JsonObject inputs&&inputs["pricingPolicy"] is {} policy&&
        JsonNode.DeepEquals(policy,JsonSerializer.SerializeToNode(selected??PricingPolicy,RiskJobs.Json));
    internal sealed record PreparedReportingFx(FxReportingSelection Selection,FxObservedTable Table,Guid TableRevisionId,
        ImmutableDictionary<ReferenceKey,ImmutableArray<FxTableLeg>> Paths,ImmutableArray<FxBumpSpecification> Bumps,
        string CurrencyLabel,DateOnly ValuationDate,DateTimeOffset KnownAt)
    {
        public FxWorkspaceStore.RetainedFxTablePin Pin=>new(
            FxWorkspaceStore.ReportingFxPinPurpose,Table.TableId,TableRevisionId,Table.Revision,Table.Code,
            Table.ReferenceRevision.CatalogId,Table.ReferenceRevision.RevisionId);
    }
    internal sealed record Prepared(PortfolioRiskRequest Request,RiskDetail Detail,
        ImmutableArray<Guid> BookIds,ImmutableArray<JsonElement> Books,PortfolioValuation.Prepared Portfolio,
        ImmutableArray<PortfolioCurveBump> Bumps,ImmutableArray<PortfolioCurveShift> Stress,
        ImmutableArray<(PreviewData Data,InputFrame Frame)> SupplementalMarkets)
    {internal PortfolioJointRisk.Resolved? Joint{get;init;} internal AlignedFactorHistory? History{get;init;}
        internal ImmutableArray<CurveRiskSettingsReceipt> PriceSettings{get;init;}=[];
        internal ImmutableArray<VolatilityRiskSettingsReceipt> VolatilitySettings{get;init;}=[];
        internal string? PriceSettingsAdmission{get;init;}
        internal MonteCarloGeneration? Simulation{get;init;}
        internal bool RetainedReport{get;init;}
        internal PreparedLifecyclePortfolio? Economic{get;init;}
        internal ImmutableArray<PortfolioRiskAxis> HistoricalAxes{get;init;}=[];
        internal ImmutableArray<PortfolioCurveBump> HistoricalComparisonBumps{get;init;}=[];
        internal ImmutableArray<PortfolioVolSurfaceBump> VolatilityBumps{get;init;}=[];
        internal ImmutableArray<PortfolioVolSurfaceShift> VolatilityStress{get;init;}=[];
        internal PreparedReportingFx? ReportingFx{get;init;}
        internal ImmutableArray<FxBumpSpecification> FxBumps{get;init;}=[];}

    public async Task<object> Catalog(NpgsqlConnection connection,PreviewData data,InputFrame frame,PortfolioRiskCatalogRequest body,CancellationToken ct)
    {
        var pricing=await SelectedPricingPolicy(connection,body,ct);
        var (portfolio,_,_)=await PreparePortfolio(connection,data,frame,body.BookIds,body.PortfolioIds,pricing,ct,tradeIds:body.TradeIds,fxValuation:body.FxValuation);
        var markets=portfolio.Markets.Select(m=>m.Data).ToImmutableArray();
        var available=portfolio.Markets.SelectMany(m=>m.Data.Model.QuoteFactors(m.Snapshot)).ToImmutableArray();
        var axes=CurveRiskAxes.Catalog(portfolio,ct);
        var held=CurveRiskAxes.Held(portfolio,axes,ct);
        var defaults=await CurveShockSizing.Offers(database,connection,portfolio,frame.At,axes,ct);
        var targets=axes.Select(a=>Target(markets,a,defaults[a.Id])).Concat(axes.Where(a=>a.Target is ParallelCurveTarget).Select(a=>
            (object)new{id=a.Id+":bucket",label=a.Label.Replace("all retained contracts","delivery bucket",StringComparison.Ordinal)
                    .Replace("all retained outputs","delivery bucket",StringComparison.Ordinal),
                coordinate=CurveRiskAxes.Coordinate(a.Coordinate),kind="delivery_bucket",unit=Unit(markets,a.Unit),priceUnit=PriceUnitReference(a.Unit),
                factor=new CurveRiskAxisRequest(CurveRiskAxes.Coordinate(a.Coordinate),new("delivery_bucket",a.Target.Curve,
                    Convention:DeliveryBucketCurveTarget.WholeDelivery)),shockDefault=defaults[a.Id]})).ToArray();
        var volSurfaceTargets=await VolSurfaceTargets(connection,portfolio,markets,frame.At,ct);
        var curveVolTargets=await CurveVolTargets(connection,portfolio,markets,frame.At,ct);
        var volatilityDynamicsChoices=VolatilityDynamicsApply(portfolio)
            ?new object[]{
                new{id=VolSurfaceDynamics.StickyStrike,label="Sticky strike (v1)"},
                new{id=VolSurfaceDynamics.StickyMoneynessModel,label="Sticky moneyness (model v1)"}}
            :Array.Empty<object>();
        var volBumpConventions=new{absolute=ConnectedVolatilityBump.AbsoluteConvention,relative=ConnectedVolatilityBump.RelativeConvention,modelParameter=ConnectedVolatilityBump.ModelParameterConvention};
        var volStressConventions=new{absolute=VolatilityShift.ParentAdditive,relative=VolatilityShift.ParentMultiplicative,modelParameter=VolatilityShift.ModelParameterAdditive};
        return new{context=portfolio.Context,snapshotId=frame.Id,factors=portfolio.Factors.Select(f=>Factor(markets,CurveRiskAxes.Quote(portfolio,f,ct))),
            availableFactors=available.Select(f=>Factor(markets,CurveRiskAxes.Quote(portfolio,f,ct))),scenarioTargets=targets,
            volSurfaceTargets,
            curveVolTargets,
            volatilityDynamicsChoices,
            volatilityBumpConventions=volBumpConventions,
            volatilityStressConventions=volStressConventions,
            heldContractTargets=held.Contracts,heldCurveTargets=held.Curves,
            heldContractsWithoutTarget=held.ContractsWithoutTarget,heldCurvesWithoutTarget=held.CurvesWithoutTarget,
            books=portfolio.Positions.GroupBy(p=>p.BookId).Select(g=>new{bookId=g.Key}),excludedPositions=portfolio.Excluded,
            measures=portfolio.Positions.Select(p=>p.Measure).Distinct().Order().Select(m=>new{measure=m,measureLabel=MeasureLabel(m)}),
            bumpConvention=ConnectedRiskBump.Convention,stressConvention=CurveShift.ParentAdditive,convention=Convention,
            numericalPolicy=RiskEngine.ExactNumericalPolicy,
            numericalPolicies=new object[]{
                new{id=RiskEngine.ExactNumericalPolicy,label="Exact rational portfolio repricing",optIn=false},
                new{id=DeterministicBinary64.PolicyId,label="Deterministic IEEE-754 binary64 (explicit opt-in)",optIn=true}},
            pricingPolicy=pricing,
            history=HistoryCapabilities(portfolio),limits=Limits,
            parametric=ParametricCapabilities(),historical=HistoricalCapabilities(),monteCarlo=MonteCarloCapabilities(portfolio),
            volatilityInputs=portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts).SelectMany(c=>c.Volatility).Distinct().OrderBy(v=>v.Id),
            joint=new{convention=PortfolioJointRiskRequest.Version1,volatilityShiftConvention=VolatilityShift.ParentAdditive,
                relativeVolatilityShiftConvention=VolatilityShift.ParentMultiplicative,
                volatilityBumpConventions=volBumpConventions,
                volatilityStressConventions=volStressConventions,
                scenarioConvention=ConnectedRiskScenarioSet.Independent,bumpConvention=ConnectedRiskBump.Convention,shiftConvention=CurveShift.ParentAdditive,
                derivativeConvention=ConnectedFiniteDifferenceRequest.HalfNominalDouble,maxScenarios=PortfolioJointRisk.MaxScenarios,
                maxShifts=PortfolioJointRisk.MaxShifts,maxAxes=RiskEngine.MaxSensitivityAxes,maxMixed=RiskEngine.MaxMixedSensitivities,
                maxResultValues=RiskEngine.MaxJointResultValues,maxOptionTreeNodes=PortfolioJointCalculation.MaximumOptionTreeNodes}};
    }

    private static string SliceLabel(SurfaceSliceKey slice)=>
        $"{slice.UnderlyingCode} · {slice.ExpiryAt.ToUniversalTime().ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)}";

    private static string CurveName(ImmutableArray<PreviewData> markets,Guid definitionRevisionId,string curveCode)
    {
        var market=markets.FirstOrDefault(m=>m.DefinitionRevision.RevisionId==definitionRevisionId);
        if(market is not null&&market.Definitions.TryGetValue("curves",out var rows)&&
            rows.FirstOrDefault(r=>r.Text("code")==curveCode) is {ValueKind:JsonValueKind.Object} found&&
            found.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(name.GetString()))
            return name.GetString()!;
        return curveCode;
    }

    private async Task<object[]> CurveVolTargets(NpgsqlConnection connection,PortfolioValuation.Prepared portfolio,
        ImmutableArray<PreviewData> markets,DateTimeOffset asOf,CancellationToken ct)
    {
        var catalog=database.Manifest.CatalogId;
        var contextId=portfolio.Context.ContextId!.Value;
        var activeDirect=portfolio.Markets
            .SelectMany(m=>m.Connected.UnitContracts.SelectMany(c=>c.Volatility)
                .Where(v=>v.SourceKind==VolatilityInput.CurveTermStructureSource&&v.SurfaceId is not null)
                .Select(v=>(DefRev:m.Snapshot.Definitions.RevisionId,SurfaceId:v.SurfaceId!.Value,v.BucketMonth,v.Id)))
            .ToArray();
        if(activeDirect.Length==0)return [];
        var curveByTargetId=new Dictionary<(Guid DefRev,Guid SurfaceId),string>();
        foreach(var market in markets)
        {
            var rev=market.DefinitionRevision.RevisionId;
            if(!market.Definitions.TryGetValue("curves",out var rows))continue;
            foreach(var row in rows)
            {
                var code=row.Text("code");
                curveByTargetId[(rev,CurveVolatilityTermStructures.TargetId(catalog,rev,code))]=code;
            }
        }
        var grouped=activeDirect
            .Where(x=>curveByTargetId.ContainsKey((x.DefRev,x.SurfaceId)))
            .GroupBy(x=>(x.DefRev,x.SurfaceId,Curve:curveByTargetId[(x.DefRev,x.SurfaceId)]))
            .OrderBy(g=>g.Key.Curve,StringComparer.Ordinal)
            .ThenBy(g=>g.Key.DefRev)
            .ToArray();
        if(grouped.Length==0)return [];
        var owners=grouped.Select(g=>new CurveVolShockOwner(catalog,g.Key.DefRev,g.Key.Curve)).Distinct().ToImmutableArray();
        var defaultStates=await CurveVolShockDefaultStore.ReadActive(connection,catalog,contextId,asOf,owners,ct);
        var defaultsByOwner=defaultStates.ToDictionary(s=>(s.Owner.DefinitionRevisionId,s.Owner.CurveCode),s=>s.Selected);
        return [..grouped.Select(g=>
        {
            var wholeTarget=PortfolioVolSurfaceTarget.FromCurve(catalog,g.Key.DefRev,g.Key.Curve);
            var curveName=CurveName(markets,g.Key.DefRev,g.Key.Curve);
            defaultsByOwner.TryGetValue((g.Key.DefRev,g.Key.Curve),out var activeDefault);
            var buckets=g.Where(x=>x.BucketMonth is not null)
                .GroupBy(x=>x.BucketMonth!.Value)
                .OrderBy(bg=>bg.Key)
                .Select(bg=>
                {
                    var bucketTarget=PortfolioVolSurfaceTarget.FromCurve(catalog,g.Key.DefRev,g.Key.Curve,bg.Key);
                    var monthText=bg.Key.ToString("yyyy-MM",CultureInfo.InvariantCulture);
                    return (object)new
                    {
                        id=bucketTarget.Id,
                        month=monthText,
                        label=bg.Key.ToString("MMM yyyy",CultureInfo.InvariantCulture),
                        activeInputCount=bg.Select(x=>x.Id).Distinct().Count(),
                        target=bucketTarget.Request
                    };
                }).ToArray();
            return (object)new
            {
                id=wholeTarget.Id,
                kind=PortfolioVolSurfaceTarget.CurveVolKind,
                label=curveName==g.Key.Curve?curveName:$"{curveName} ({g.Key.Curve})",
                definitionRevisionId=g.Key.DefRev,
                curveCode=g.Key.Curve,
                curveName,
                surfaceRevisionId=g.Key.SurfaceId,
                target=wholeTarget.Request,
                activeInputCount=g.Select(x=>x.Id).Distinct().Count(),
                buckets,
                shockDefault=activeDefault is null?null:new{id=activeDefault.Id,revision=activeDefault.Revision,basis=activeDefault.Default.Basis,amount=activeDefault.Default.Amount}
            };
        })];
    }

    private async Task<object[]> VolSurfaceTargets(NpgsqlConnection connection,PortfolioValuation.Prepared portfolio,
        ImmutableArray<PreviewData> markets,DateTimeOffset asOf,CancellationToken ct)
    {
        if(portfolio.VolSurfaceBindings.IsEmpty)return [];
        var catalog=database.Manifest.CatalogId;
        var contextId=portfolio.Context.ContextId!.Value;
        var owners=portfolio.VolSurfaceBindings.Select(b=>new VolSurfaceShockOwner(catalog,b.DefinitionId,b.DefinitionVersion)).Distinct().ToImmutableArray();
        var shockStates=await VolSurfaceShockDefaultStore.ReadActive(connection,catalog,contextId,asOf,owners,ct);
        var shocksByDef=shockStates.ToDictionary(s=>(s.Owner.DefinitionId,s.Owner.Version),s=>s.Selected);
        var rawDefs=await LifecycleNative.Read(connection,"SELECT security.read_vol_surface_definitions($1,$2::uuid)::text",ct,catalog,contextId);
        var defsByKey=new Dictionary<(Guid Id,int Version),(string Code,string Name,string? TransportWingRule,string? ArbitragePolicy)>();
        foreach(var item in rawDefs.EnumerateArray())
            if(item.Text("state")=="published")
                defsByKey[(item.Id("id"),item.GetProperty("version").GetInt32())]=(item.Text("code"),item.Text("name"),
                    item.TryGetProperty("transportWingRule",out var rule)&&rule.ValueKind==JsonValueKind.String?rule.GetString():null,
                    item.TryGetProperty("arbitragePolicy",out var arbPol)&&arbPol.ValueKind==JsonValueKind.String?arbPol.GetString():null);
        var allVolInputs=portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts).SelectMany(c=>c.Volatility)
            .Where(v=>v.SurfaceId is not null).ToArray();
        var activeCounts=allVolInputs.GroupBy(v=>v.SurfaceId!.Value).ToDictionary(g=>g.Key,g=>g.Count());
        var activeSlicesBySurface=allVolInputs
            .Where(v=>v.Transport?.Slice is not null)
            .GroupBy(v=>v.SurfaceId!.Value)
            .ToDictionary(g=>g.Key,g=>g
                .GroupBy(v=>new SurfaceSliceKey(v.Transport!.Slice!.ExpiryAt.ToUniversalTime(),v.Transport!.Slice!.UnderlyingCode))
                .OrderBy(sg=>sg.Key.ExpiryAt).ThenBy(sg=>sg.Key.UnderlyingCode,StringComparer.Ordinal)
                .Select(sg=>(Slice:sg.Key,Count:sg.Count(),Status:sg.First().Transport!.ExpiryStatus,Parameters:sg.First().Transport!.Parameters))
                .ToArray());
        var boundCurvesByProduct=portfolio.CurveVolSurfaceBindings
            .Where(cb=>cb.SourceMode==CurveVolatilityTermStructures.ListedSurfaceAtmMode&&cb.Product is not null)
            .GroupBy(cb=>(cb.DefinitionRevisionId,cb.Product!))
            .ToDictionary(g=>g.Key,g=>g.OrderBy(x=>x.CurveCode,StringComparer.Ordinal).Select(cb=>(object)new
            {
                definitionRevisionId=cb.DefinitionRevisionId,
                curveCode=cb.CurveCode,
                curveName=CurveName(markets,cb.DefinitionRevisionId,cb.CurveCode),
                bindingId=cb.BindingId,
                bindingRevision=cb.BindingRevision
            }).ToArray());
        var surfaceBound=portfolio.Policy.FuturesOptions?.ScenarioPolicy==FuturesOptionPricing.SurfaceBoundScenarioPolicy;
        var heldOptionProducts=surfaceBound?[]:HeldOptionProducts(portfolio);
        static object? FormatSmileParameters(string modelId,SmileParameters? p)=>p is null?null:modelId==VolModels.SviRaw
            ?new{a=p.A.ToString(),b=p.B.ToString(),rho=p.Rho?.ToString(),m=p.M?.ToString(),sigma=p.Sigma?.ToString()}
            :new{a=p.A.ToString(),b=p.B.ToString(),c=p.C?.ToString()};
        return [..portfolio.VolSurfaceBindings
            .Where(pin=>surfaceBound||!heldOptionProducts.Contains(pin.Product))
            .Select(pin=>
        {
            var target=PortfolioVolSurfaceTarget.FromPin(pin);
            var productName=OptionProductName(markets,pin.Product);
            defsByKey.TryGetValue((pin.DefinitionId,pin.DefinitionVersion),out var def);
            shocksByDef.TryGetValue((pin.DefinitionId,pin.DefinitionVersion),out var active);
            portfolio.BoundVolSurfaces.TryGetValue(pin.SurfaceRevisionId,out var boundSurface);
            var sliceRows=activeSlicesBySurface.GetValueOrDefault(pin.SurfaceRevisionId)??[];
            var slices=sliceRows.Select(row=>
            {
                var surfaceExpiry=boundSurface?.Result.Expiries.FirstOrDefault(e=>
                    e.ExpiryAt.ToUniversalTime()==row.Slice.ExpiryAt&&e.UnderlyingCode==row.Slice.UnderlyingCode);
                var status=surfaceExpiry?.Status??row.Status;
                var parameters=surfaceExpiry?.Parameters??row.Parameters;
                var sliceTarget=target with{Slice=row.Slice};
                return (object)new
                {
                    id=sliceTarget.Id,
                    expiryAt=row.Slice.ExpiryAt,
                    underlyingCode=row.Slice.UnderlyingCode,
                    label=SliceLabel(row.Slice),
                    status,
                    fitted=status=="fitted",
                    activeSeriesCount=row.Count,
                    parameters=FormatSmileParameters(pin.Model,parameters),
                    target=sliceTarget.Request
                };
            }).ToArray();
            var modelParameters=VolModels.Require(pin.Model).Parameters.Select(p=>(object)new
            {
                name=p.Name,
                label=p.Label,
                measure=p.Measure,
                measureLabel=p.MeasureLabel,
                factorUnit=p.FactorUnit.Dimension,
                unitLabelSuffix=p.UnitLabelSuffix,
                perUnit=p.PerUnit.ToString(),
                maxBumpSize=p.MaxBumpSize.ToString(),
                collinearWithBasis=p.CollinearWithBasis
            }).ToArray();
            var boundCurves=boundCurvesByProduct.GetValueOrDefault((pin.DefinitionRevisionId,pin.Product))??[];
            return (object)new
            {
                id=target.Id,
                label=$"{productName} ({pin.Product.Code})",
                target=target.Request,
                surfaceRevisionId=pin.SurfaceRevisionId,
                bindingId=pin.BindingId,
                bindingRevision=pin.BindingRevision,
                productCode=pin.Product.Code,
                productName,
                definitionId=pin.DefinitionId,
                definitionVersion=pin.DefinitionVersion,
                definitionCode=def.Code??pin.Product.Code,
                definitionName=def.Name??pin.Product.Code,
                transportWingRule=def.TransportWingRule,
                arbitragePolicy=def.ArbitragePolicy,
                arbitrage=boundSurface?.Result.Arbitrage is {} arb?new{policy=arb.Policy,status=arb.Status,violationCount=arb.ViolationCount}:null,
                model=pin.Model,
                solverPolicy=pin.SolverPolicy,
                activeSeriesCount=activeCounts.GetValueOrDefault(pin.SurfaceRevisionId),
                allActiveSlicesFitted=sliceRows.Length>0?sliceRows.All(r=>r.Status=="fitted"):boundSurface?.Result.Expiries.Any(e=>e.Status=="fitted")==true,
                boundCurves,
                slices,
                modelParameters,
                shockDefault=active is null?null:new{id=active.Id,revision=active.Revision,basis=active.Default.Basis,amount=active.Default.Amount}
            };
        })];
    }

    // The held targets a preset shocks in the books (blotter-desk.md, Risk report inline), as the catalog offers them and in its
    // order: each with its exact price unit and that unit's label. Whether the option volatility dynamics choice applies to the
    // books comes with them.
    internal async Task<(ImmutableArray<(PortfolioRiskAxis Axis,string Unit)> Targets,bool VolatilityDynamicsApply)> Held(NpgsqlConnection connection,
        PreviewData data,InputFrame frame,ImmutableArray<Guid> bookIds,bool curves,CancellationToken ct)
    {
        var (portfolio,_,_)=await PreparePortfolio(connection,data,frame,bookIds,[],PricingPolicy,ct);
        var axes=CurveRiskAxes.Catalog(portfolio,ct);var held=CurveRiskAxes.Held(portfolio,axes,ct);
        var markets=portfolio.Markets.Select(m=>m.Data).ToImmutableArray();
        var chosen=(curves?held.Curves:held.Contracts).ToHashSet(StringComparer.Ordinal);
        return ([..axes.Where(a=>chosen.Contains(a.Id)).Select(a=>(a,Unit(markets,a.Unit)))],VolatilityDynamicsApply(portfolio));
    }
    // A request for the books that bumps each factor under the conventions and policies the catalog states, stating the option
    // volatility dynamics where the choice applies and nothing elsewhere.
    internal static PortfolioRiskRequest Request(FuturesReadRequest context,ImmutableArray<Guid> bookIds,
        IEnumerable<(CurveRiskAxisRequest Factor,ExactDecimal Size)> bumps,string? volatilityDynamics)=>
        new(context,bookIds,[],[..bumps.Select(b=>new CurveBumpRequest(b.Factor,b.Size.ToString(),ConnectedRiskBump.Convention))],
            Convention,RiskEngine.ExactNumericalPolicy,PricingPolicy,Stress:[],VolatilityDynamics:volatilityDynamics);

    // A queued run retains its connected graphs, the positions its submission left out (D220), and any pinned volatility surfaces
    // and curve-to-surface ATM bindings, preparing exactly the positions and revisions its submission admitted.
    internal readonly record struct RetainedRun(ImmutableArray<ConnectedMarketEvidence>? Graphs,ImmutableArray<ExcludedPosition> Excluded,
        ImmutableDictionary<(Guid DefinitionRevisionId,VolSurfaceProductRef Product),WorkerBoundVolSurface>? WorkerVolSurfaces=null,
        ImmutableDictionary<(Guid DefinitionRevisionId,string CurveCode),WorkerCurveVolBinding>? WorkerCurveVolBindings=null,
        FxWorkspaceStore.WorkerFxTableSet? WorkerFxTables=null);
    private async Task<(PortfolioValuation.Prepared Portfolio,ImmutableArray<Guid> BookIds,ImmutableArray<JsonElement> Books)> PreparePortfolio(
        NpgsqlConnection connection,PreviewData data,InputFrame frame,ImmutableArray<Guid> bookIds,ImmutableArray<Guid> portfolioIds,
        PortfolioValuationPolicy policy,CancellationToken ct,ImmutableArray<(PreviewData Data,InputFrame Frame)> supplemental=default,RetainedRun? retained=null,
        ImmutableArray<Guid>? tradeIds=null,string? volatilityDynamics=null,FxValuationSelection? fxValuation=null)
    {
        PortfolioValuation.ValidatePolicy(policy);
        if(policy.FuturesOptions?.Physical is not null)await FuturesOptionPhysicalPermissionAdmission.Capture(connection,database,ct);
        if(frame.ContextId is not {} contextId||bookIds.IsDefault||portfolioIds.IsDefault)
            throw new MarketDataException("risk_context","Select the shared financial context and explicit book and portfolio scopes.");
        var context=(await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection,contextId,ct)).Context;
        var books=await BookScope.Read(connection,database.Manifest.CatalogId,ct);
        var selected=BookScope.Select(books,bookIds,portfolioIds).Select(b=>b.Id("id")).Order().ToImmutableArray();
        if(selected.IsEmpty)throw new MarketDataException("risk_position","Select visible books before running risk.");
        var trades=await RiskTradeScope.Resolve(connection,database.Manifest.CatalogId,selected,tradeIds,ct);
        var valuation=new PortfolioValuation(database);var snapshot=data.Snapshot(frame);
        var portfolio=retained is {} run?
            await valuation.Prepare(connection,data,frame,snapshot,context,selected,policy,supplemental,run.Excluded,ct,run.Graphs,selection:trades,
                workerVolSurfaces:run.WorkerVolSurfaces,volatilityDynamics:volatilityDynamics,workerCurveVolBindings:run.WorkerCurveVolBindings,
                workerFxTables:run.WorkerFxTables?.CustomCurveTables,fxValuation:fxValuation,workerInstrumentFxTable:run.WorkerFxTables?.InstrumentTable):
            await valuation.PrepareValued(connection,data,frame,snapshot,context,selected,policy,supplemental,ct,trades,volatilityDynamics,fxValuation:fxValuation);
        return (portfolio,selected,books);
    }

    // The option volatility dynamics choice applies where the books value something from a bound volatility surface and any
    // listed options they hold are priced from bound surfaces too. The catalog offers the choice exactly there, a request states
    // it exactly there (D522), and a result names the dynamics only there.
    internal static bool VolatilityDynamicsApply(PortfolioValuation.Prepared portfolio)=>
        !portfolio.VolSurfaceBindings.IsEmpty&&
        (portfolio.Policy.FuturesOptions?.ScenarioPolicy==FuturesOptionPricing.SurfaceBoundScenarioPolicy||portfolio.Options is null);
    internal static void RequireVolatilityDynamics(string? dynamics,PortfolioValuation.Prepared portfolio)
    {
        var applies=VolatilityDynamicsApply(portfolio);
        if(applies&&dynamics is null)throw new MarketDataException("vol_dynamics",VolSurfaceBindingStore.Refusal("vol_dynamics"));
        if(!applies&&dynamics is not null)throw new MarketDataException("vol_dynamics_policy",VolSurfaceBindingStore.Refusal("vol_dynamics_policy"));
    }
    // The option volatility dynamics a result names. A sensitivity or joint request states its choice where the choice applies. The
    // parametric, historical and Monte Carlo methods take none: they value options under sticky strike, a fixed term of theirs
    // (D522), which their results name wherever the choice would apply to the books.
    internal static string? ResultVolatilityDynamics(PortfolioRiskRequest request,PortfolioValuation.Prepared portfolio)=>
        request.Parametric is null&&request.Historical is null&&request.MonteCarlo is null?request.VolatilityDynamics
            :VolatilityDynamicsApply(portfolio)?VolSurfaceDynamics.StickyStrike:null;

    private static HashSet<VolSurfaceProductRef> HeldOptionProducts(PortfolioValuation.Prepared portfolio)
    {
        var products=new HashSet<VolSurfaceProductRef>();
        if(portfolio.OptionCalibrations.IsEmpty)return products;
        foreach(var cal in portfolio.OptionCalibrations)
        {
            var market=portfolio.Markets.FirstOrDefault(m=>m.Data.ReferenceRevision==cal.Series.Revision);
            if(market?.Data.References.TryGetValue("futures_option_series",out var rows)==true&&
                rows.FirstOrDefault(r=>r.Text("code")==cal.Series.Code) is {ValueKind:JsonValueKind.Object} seriesRow)
                products.Add(new VolSurfaceProductRef(cal.Series.Revision.CatalogId,cal.Series.Revision.RevisionId,seriesRow.Text("product_code")));
        }
        return products;
    }

    internal sealed class VolatilityShockResolver
    {
        private static readonly ExactDecimal One=ExactDecimal.Parse("1");
        private static readonly ExactDecimal Two=ExactDecimal.Parse("2");
        private static readonly ExactDecimal NegOne=ExactDecimal.Parse("-1");
        private readonly Guid catalogId;
        private readonly PortfolioValuation.Prepared portfolio;
        private readonly bool surfaceBound;
        private readonly Dictionary<(Guid DefinitionRevisionId,VolSurfaceProductRef Product),PortfolioVolSurfaceTarget> boundByKey;
        private readonly HashSet<(Guid DefinitionRevisionId,string CurveCode)> atmBoundCurves;
        private readonly HashSet<VolSurfaceProductRef> heldOptionProducts;
        private readonly Dictionary<Guid,Dictionary<SurfaceSliceKey,bool>> activeSlicesBySurface;
        private readonly Dictionary<(Guid DefinitionRevisionId,string CurveCode),HashSet<DateOnly>> activeCurveMonths;

        internal VolatilityShockResolver(Guid catalogId,PortfolioValuation.Prepared portfolio)
        {
            this.catalogId=catalogId;
            this.portfolio=portfolio;
            surfaceBound=portfolio.Policy.FuturesOptions?.ScenarioPolicy==FuturesOptionPricing.SurfaceBoundScenarioPolicy;
            boundByKey=portfolio.VolSurfaceBindings.ToDictionary(b=>(b.DefinitionRevisionId,b.Product),PortfolioVolSurfaceTarget.FromPin);
            atmBoundCurves=portfolio.CurveVolSurfaceBindings
                .Where(b=>b.SourceMode==CurveVolatilityTermStructures.ListedSurfaceAtmMode)
                .Select(b=>(b.DefinitionRevisionId,b.CurveCode))
                .ToHashSet();
            heldOptionProducts=surfaceBound?[]:HeldOptionProducts(portfolio);
            activeSlicesBySurface=portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts).SelectMany(c=>c.Volatility)
                .Where(v=>v.SurfaceId is not null&&v.Transport?.Slice is not null)
                .GroupBy(v=>v.SurfaceId!.Value)
                .ToDictionary(g=>g.Key,g=>g
                    .GroupBy(v=>new SurfaceSliceKey(v.Transport!.Slice!.ExpiryAt.ToUniversalTime(),v.Transport!.Slice!.UnderlyingCode))
                    .ToDictionary(sg=>sg.Key,sg=>sg.All(v=>v.Transport!.ExpiryStatus=="fitted")));
            var curveByTarget=new Dictionary<(Guid DefRev,Guid SurfaceId),string>();
            foreach(var market in portfolio.Markets)
            {
                var rev=market.Snapshot.Definitions.RevisionId;
                if(!market.Data.Definitions.TryGetValue("curves",out var curves))continue;
                foreach(var row in curves)
                {
                    var code=row.Text("code");
                    curveByTarget[(rev,CurveVolatilityTermStructures.TargetId(catalogId,rev,code))]=code;
                }
            }
            activeCurveMonths=new();
            foreach(var market in portfolio.Markets)
            {
                var rev=market.Snapshot.Definitions.RevisionId;
                foreach(var v in market.Connected.UnitContracts.SelectMany(c=>c.Volatility)
                    .Where(v=>v.SourceKind==VolatilityInput.CurveTermStructureSource&&v.SurfaceId is not null))
                {
                    if(!curveByTarget.TryGetValue((rev,v.SurfaceId!.Value),out var curveCode))continue;
                    if(!activeCurveMonths.TryGetValue((rev,curveCode),out var months))
                        activeCurveMonths[(rev,curveCode)]=months=[];
                    if(v.BucketMonth is {} bm)months.Add(bm);
                }
            }
        }

        internal PortfolioVolSurfaceTarget ResolveTarget(VolSurfaceShockTargetRequest? target,string invalidCode="risk_factor")
        {
            if(target is null||target.DefinitionRevisionId==Guid.Empty)
                throw new MarketDataException(invalidCode,"Select an exact volatility surface or curve volatility target.");
            if(target.Kind==PortfolioVolSurfaceTarget.CurveVolKind)
            {
                if(target.Product is not null||target.Slice is not null||
                    string.IsNullOrWhiteSpace(target.Curve)||target.Curve.Trim()!=target.Curve||target.Curve.Length>64)
                    throw new MarketDataException(invalidCode,"Select an exact outright curve code and optional yyyy-MM bucket month for a curve volatility target.");
                if(atmBoundCurves.Contains((target.DefinitionRevisionId,target.Curve)))
                    throw new MarketDataException("curve_vol_surface_bound_target",CurveVolSurfaceBindingStore.Refusal("curve_vol_surface_bound_target"));
                if(!activeCurveMonths.TryGetValue((target.DefinitionRevisionId,target.Curve),out var months))
                    throw new MarketDataException(invalidCode,"The selected curve volatility target has no active direct curve volatility marks in this portfolio scope.");
                if(target.BucketMonth is not null)
                {
                    if(target.BucketMonth.Length!=7||
                        !DateOnly.TryParseExact(target.BucketMonth+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var month)||
                        month<new DateOnly(1901,1,1)||month>=new DateOnly(2200,1,1))
                        throw new MarketDataException(invalidCode,"Supply monthly curve volatility bucket targets as yyyy-MM.");
                    if(!months.Contains(month))
                        throw new MarketDataException(invalidCode,"The selected monthly volatility bucket has no active curve volatility marks in this portfolio scope.");
                    return PortfolioVolSurfaceTarget.FromCurve(catalogId,target.DefinitionRevisionId,target.Curve,month);
                }
                return PortfolioVolSurfaceTarget.FromCurve(catalogId,target.DefinitionRevisionId,target.Curve);
            }
            if(target.Kind is not null)
                throw new MarketDataException(invalidCode,"Select a supported volatility target kind.");
            if(target.Product is null||target.Curve is not null||target.BucketMonth is not null)
                throw new MarketDataException(invalidCode,"Select an exact bound volatility surface target.");
            var product=VolSurfaceBindingStore.NormalizeProduct(target.Product);
            if(!boundByKey.TryGetValue((target.DefinitionRevisionId,product),out var resolved))
            {
                if(!surfaceBound)
                    throw new MarketDataException("vol_surface_shock_policy",VolSurfaceBindingStore.Refusal("vol_surface_shock_policy"));
                throw new MarketDataException(invalidCode,"The selected volatility surface target is not a bound volatility surface in this portfolio scope.");
            }
            if(!surfaceBound&&heldOptionProducts.Contains(product))
                throw new MarketDataException("vol_surface_shock_policy",VolSurfaceBindingStore.Refusal("vol_surface_shock_policy"));
            if(target.Slice is not {} sliceReq)return resolved;
            if(sliceReq.ExpiryAt==default||string.IsNullOrWhiteSpace(sliceReq.UnderlyingCode)||
                sliceReq.UnderlyingCode.Trim()!=sliceReq.UnderlyingCode||sliceReq.UnderlyingCode.Length>64)
                throw new MarketDataException(invalidCode,"Select an exact expiry timestamp and underlying code for a per-slice volatility surface shock.");
            var sliceKey=new SurfaceSliceKey(sliceReq.ExpiryAt.ToUniversalTime(),sliceReq.UnderlyingCode);
            if(!activeSlicesBySurface.TryGetValue(resolved.SurfaceRevisionId,out var activeSlices)||!activeSlices.ContainsKey(sliceKey))
                throw new MarketDataException(invalidCode,"The selected volatility surface expiry slice has no active solved options or ATM-bound curve months in this portfolio scope.");
            return resolved with{Slice=sliceKey};
        }

        private void RequireFittedForModelParameter(PortfolioVolSurfaceTarget target)
        {
            if(target.Slice is {} slice)
            {
                if(!activeSlicesBySurface.TryGetValue(target.SurfaceRevisionId,out var slices)||!slices.TryGetValue(slice,out var fitted)||!fitted)
                    throw new MarketDataException("vol_model_param_unfitted",VolSurfaceBindingStore.Refusal("vol_model_param_unfitted"));
                return;
            }
            if(activeSlicesBySurface.TryGetValue(target.SurfaceRevisionId,out var allSlices)&&allSlices.Count>0)
            {
                if(allSlices.Values.Any(f=>!f))
                    throw new MarketDataException("vol_model_param_unfitted",VolSurfaceBindingStore.Refusal("vol_model_param_unfitted"));
                return;
            }
            if(!portfolio.BoundVolSurfaces.TryGetValue(target.SurfaceRevisionId,out var bs)||!bs.Result.Expiries.Any(e=>e.Status=="fitted"))
                throw new MarketDataException("vol_model_param_unfitted",VolSurfaceBindingStore.Refusal("vol_model_param_unfitted"));
        }

        internal PortfolioVolSurfaceBump ResolveBump(VolSurfaceBumpRequest b,bool requireHalfNominalDouble=false,string invalidCode="risk_bump")
        {
            var target=ResolveTarget(b.Target,invalidCode=="risk_bump"?"risk_factor":invalidCode);
            ExactDecimal size;
            try{size=ExactDecimal.Parse(b.Size??"");}
            catch(Exception error)when(error is MarketDataException or FormatException or OverflowException or ArgumentException)
            {throw new MarketDataException(invalidCode,"Choose a positive volatility bump with a matching symmetric convention.");}
            if(size.CompareTo(default)<=0)
                throw new MarketDataException(invalidCode,"Choose a positive volatility bump with a matching symmetric convention.");
            if(requireHalfNominalDouble)
            {
                try{_=size.DivideExact(Two);_=size*Two;}
                catch(MarketDataException){throw new MarketDataException(invalidCode,"Choose an exact half-nominal-double volatility bump size.");}
            }
            if(b.Basis==ConnectedVolatilityBump.ModelParameterBasis)
            {
                if(target.IsCurveVol||b.Convention!=ConnectedVolatilityBump.ModelParameterConvention||string.IsNullOrWhiteSpace(b.Parameter))
                    throw new MarketDataException(invalidCode,"Choose an explicit model parameter and symmetric convention on a bound listed-option surface.");
                var spec=VolModels.Require(target.Model).RequireParameter(b.Parameter);
                var boundCheck=requireHalfNominalDouble?size*Two:size;
                if(boundCheck.CompareTo(spec.MaxBumpSize)>=0)
                    throw new MarketDataException(invalidCode,$"Choose a model-parameter volatility bump for '{spec.Name}' strictly below {(requireHalfNominalDouble?spec.MaxBumpSize.DivideExact(Two):spec.MaxBumpSize)}.");
                RequireFittedForModelParameter(target);
                return new PortfolioVolSurfaceBump(target,b.Basis,size,b.Convention){Parameter=b.Parameter};
            }
            var maxBound=requireHalfNominalDouble?size*Two:size;
            if(b.Parameter is not null||maxBound.CompareTo(One)>=0||
                !(b.Basis==VolSurfaceShockDefault.Absolute&&b.Convention==ConnectedVolatilityBump.AbsoluteConvention||
                  b.Basis==VolSurfaceShockDefault.Relative&&b.Convention==ConnectedVolatilityBump.RelativeConvention))
                throw new MarketDataException(invalidCode,"Choose a positive volatility bump within bounds and a matching absolute or relative symmetric convention.");
            return new PortfolioVolSurfaceBump(target,b.Basis,size,b.Convention);
        }

        internal PortfolioVolSurfaceShift ResolveShift(VolSurfaceShiftRequest s,string invalidCode="risk_stress")
        {
            var target=ResolveTarget(s.Target,invalidCode=="risk_stress"?"risk_factor":invalidCode);
            ExactDecimal size;
            try{size=ExactDecimal.Parse(s.Size??"");}
            catch(Exception error)when(error is MarketDataException or FormatException or OverflowException or ArgumentException)
            {throw new MarketDataException(invalidCode,"Choose a nonzero additive, multiplicative (> -1), or model-parameter volatility shift.");}
            if(size==default)
                throw new MarketDataException(invalidCode,"Choose a nonzero additive, multiplicative (> -1), or model-parameter volatility shift.");
            if(s.Convention==VolatilityShift.ModelParameterAdditive)
            {
                if(target.IsCurveVol||string.IsNullOrWhiteSpace(s.Parameter))
                    throw new MarketDataException(invalidCode,"Choose an explicit model parameter on a bound listed-option surface for model-parameter volatility shifts.");
                _=VolModels.Require(target.Model).RequireParameter(s.Parameter);
                RequireFittedForModelParameter(target);
                return new PortfolioVolSurfaceShift(target,size,s.Convention){Parameter=s.Parameter};
            }
            if(s.Parameter is not null||!(s.Convention==VolatilityShift.ParentAdditive||s.Convention==VolatilityShift.ParentMultiplicative&&size.CompareTo(NegOne)>0))
                throw new MarketDataException(invalidCode,"Choose a nonzero additive or multiplicative (> -1) volatility shift.");
            return new PortfolioVolSurfaceShift(target,size,s.Convention);
        }

        internal static void RequireNoCollinearity(IEnumerable<PortfolioVolSurfaceBump> bumps)
        {
            foreach(var scopeGroup in bumps.Where(b=>!b.Target.IsCurveVol).GroupBy(b=>(b.Target.SurfaceRevisionId,b.Target.Slice)))
            {
                if(scopeGroup.Any(b=>b.ParameterSpec?.CollinearWithBasis is {} col&&scopeGroup.Any(x=>x.Basis==col)))
                    throw new MarketDataException("vol_surface_shock_collinear",VolSurfaceBindingStore.Refusal("vol_surface_shock_collinear"));
            }
        }

        internal ImmutableHashSet<Guid> TouchedInputIds(PortfolioVolSurfaceTarget target)
        {
            var ids=ImmutableHashSet.CreateBuilder<Guid>();
            foreach(var market in portfolio.Markets)
            {
                if(market.Snapshot.Definitions.RevisionId!=target.DefinitionRevisionId)continue;
                foreach(var v in market.Connected.UnitContracts.SelectMany(c=>c.Volatility))
                {
                    if(v.SurfaceId!=target.SurfaceRevisionId)continue;
                    if(target.BucketMonth is {} bm&&v.BucketMonth!=bm)continue;
                    if(target.Slice is {} sl&&(v.Transport?.Slice is not {} vs||
                        vs.ExpiryAt.ToUniversalTime()!=sl.ExpiryAt.ToUniversalTime()||vs.UnderlyingCode!=sl.UnderlyingCode))continue;
                    ids.Add(v.Id);
                }
            }
            return ids.ToImmutable();
        }
    }

    public async Task<object> Calculate(NpgsqlConnection connection,PreviewData data,InputFrame frame,PortfolioRiskRequest body,CancellationToken ct)
        =>Calculate(await Prepare(connection,data,frame,body,ct),ct);

    internal async Task<Prepared> Prepare(NpgsqlConnection connection,PreviewData data,InputFrame frame,PortfolioRiskRequest body,CancellationToken ct,
        ImmutableArray<(PreviewData Data,InputFrame Frame)> supplemental=default,RetainedRun? retained=null,
        RetainedFactorHistory? historyPlan=null,ImmutableArray<RiskHistoryObservation> historyEvidence=default,bool retainedReport=false,
        ImmutableArray<CurveRiskSettingsReceipt> retainedPriceSettings=default)
    {
        VolSurfaceDynamics.ValidateOptional(body.VolatilityDynamics);
        if(body.Convention!=Convention)
            throw new MarketDataException("risk_convention","Select the supported portfolio convention, explicit numerical policy and bounded explicit curve-coordinate or volatility bumps.");
        RequireSupportedNumericalPolicy(body.NumericalPolicy);
        var binary64=IsBinary64(body.NumericalPolicy);
        var rawVolBumps=body.VolatilityBumps is {IsDefault:false} vb?vb:ImmutableArray<VolSurfaceBumpRequest>.Empty;
        var rawVolStress=body.VolatilityStress is {IsDefault:false} vs?vs:ImmutableArray<VolSurfaceShiftRequest>.Empty;
        if(binary64)RequireBinary64RequestMode(body,rawVolBumps,rawVolStress);
        if(body.PriceSettings is not null&&(body.Economic is not null||body.Parametric is not null||body.Historical is not null||body.MonteCarlo is not null))
            throw new MarketDataException("risk_settings","This calculation does not accept the configured price-sensitivity contract.");
        if(historyPlan is null&&body.Parametric?.PriceSettings is {} statisticalSettings)
            body=body with{PriceSettings=statisticalSettings};
        if(body.VolatilityDynamics is not null&&(body.Parametric is not null||body.Historical is not null||body.MonteCarlo is not null||body.Economic is not null))
            throw new MarketDataException("vol_dynamics_policy",VolSurfaceBindingStore.Refusal("vol_dynamics_policy"));
        var hasFxBumps=body.FxBumps is {IsDefaultOrEmpty:false};
        if((body.ReportingFx is not null||body.FxValuation is not null||hasFxBumps)&&
            (body.Joint is not null||body.Parametric is not null||body.Historical is not null||body.MonteCarlo is not null||body.Economic is not null))
            throw new MarketDataException("fx_risk_mode_unsupported","Reporting-currency FX translation, FX valuation and FX sensitivity bumps are supported on standard sensitivity risk reports only, not joint, parametric, historical, Monte Carlo or economic reports.");
        if(body.Economic is {} economic)
            return await PrepareEconomic(connection,data,frame,body,economic,ct,supplemental,retained,historyPlan,historyEvidence);
        foreach(var policyHistory in new[]{body.Parametric?.History,body.Historical?.History,body.MonteCarlo?.History})
            if(policyHistory is not null)RiskPricingPolicies.RequireScopePolicy(policyHistory.Scope,policyHistory.PricingPolicy);
        var detail=body.Detail switch{null or "holdings"=>RiskDetail.Holdings,"books"=>RiskDetail.Books,
            _=>throw new MarketDataException("risk_detail","Choose holdings or books for the result detail.")};
        if(body.MonteCarlo is {} simulationRequest)ValidateMonteCarlo(body,simulationRequest);
        if(body.Historical is {} historicalRequest)ValidateHistorical(body,historicalRequest);
        var configuredVolatility=rawVolBumps.Any(b=>b?.Settings is not null)||
            body.Joint?.Derivatives?.Axes is {IsDefault:false} jointAxes&&jointAxes.Any(a=>a?.VolatilityBump?.Settings is not null);
        if(body.Joint is {} jointRequest)PortfolioJointRisk.Validate(jointRequest,body.PriceSettings is not null,configuredVolatility);
        if(body.Parametric is {} statistical)ValidateParametric(body,statistical);
        var maxBumps=detail==RiskDetail.Books?MaxBooksBumps:MaxHoldingsBumps;
        var totalRawBumps=(body.Bumps.IsDefault?0:body.Bumps.Length)+rawVolBumps.Length;
        if(body.Bumps.IsDefault||
            (body.Joint is null?body.Parametric is null&&body.Historical is null&&body.MonteCarlo is null&&totalRawBumps==0&&!hasFxBumps||totalRawBumps>maxBumps
                :!body.Bumps.IsEmpty||!rawVolBumps.IsEmpty)||
            body.Bumps.Any(b=>b is null)||rawVolBumps.Any(b=>b is null))
            throw new MarketDataException("risk_convention","Select the supported portfolio convention, explicit numerical policy and bounded explicit curve-coordinate, volatility or FX bumps.");
        var rawStressCount=(body.Stress.IsDefault?0:body.Stress.Length)+rawVolStress.Length;
        if(rawStressCount>MaxStress||(!body.Stress.IsDefault&&body.Stress.Any(s=>s is null))||rawVolStress.Any(s=>s is null))
            throw new MarketDataException("risk_stress","Select at most sixteen explicit parent-relative curve or volatility shifts.");
        var (portfolio,bookIds,books)=await PreparePortfolio(connection,data,frame,body.BookIds,body.PortfolioIds,body.PricingPolicy!,ct,supplemental,retained,body.TradeIds,body.VolatilityDynamics,body.FxValuation);
        if(binary64)ValidateBinary64Portfolio(portfolio,ct);
        var volatilitySettings=ImmutableArray.CreateBuilder<VolatilityRiskSettingsReceipt>();
        if(configuredVolatility)
        {
            var resolver=new VolatilityShockResolver(database.Manifest.CatalogId,portfolio);
            async Task<VolSurfaceBumpRequest> CompileVolatility(VolSurfaceBumpRequest bump)
            {
                if(bump.Settings is null)return bump;
                var receipt=await VolatilityRiskSettings.Resolve(database,connection,portfolio,frame.At,resolver,bump,ct);
                volatilitySettings.Add(receipt);return receipt.Bump;
            }
            var compiled=ImmutableArray.CreateBuilder<VolSurfaceBumpRequest>();
            foreach(var bump in rawVolBumps)compiled.Add(await CompileVolatility(bump));
            rawVolBumps=compiled.ToImmutable();
            if(body.Joint?.Derivatives is {} derivatives)
            {
                var compiledAxes=ImmutableArray.CreateBuilder<PortfolioSensitivityAxisRequest>();
                foreach(var axis in derivatives.Axes)
                {
                    if(axis.VolatilityBump?.Settings is null){compiledAxes.Add(axis);continue;}
                    var bump=await CompileVolatility(axis.VolatilityBump);
                    var stability=volatilitySettings[^1].Stability;
                    compiledAxes.Add(axis with{VolatilityBump=bump,
                        DeltaTolerance=stability is null?axis.DeltaTolerance:axis.DeltaTolerance with{Relative=stability.First},
                        GammaTolerance=stability is null?axis.GammaTolerance:axis.GammaTolerance with{Relative=stability.Second}});
                }
                body=body with{Joint=body.Joint with{Derivatives=derivatives with{Axes=compiledAxes.ToImmutable()}}};
            }
            if(body.PriceSettings is null&&body.Joint is {} compiledJoint)PortfolioJointRisk.Validate(compiledJoint);
        }
        // The statistical methods take no dynamics, refused above when stated: sticky strike is a fixed term of theirs (D522).
        if(body.Parametric is null&&body.Historical is null&&body.MonteCarlo is null)RequireVolatilityDynamics(body.VolatilityDynamics,portfolio);
        RequireStaticMethod(body,portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts));
        AlignedFactorHistory? history=null;
        if(body.Parametric is {} parametric)
        {
            if(!BookScope.Select(books,parametric.History.Scope.BookIds,parametric.History.Scope.PortfolioIds).Select(b=>b.Id("id")).Order().SequenceEqual(bookIds))
                throw new MarketDataException("risk_parametric_scope","History and current holdings must use exactly the same book scope.");
            history=historyPlan is null?await BuildHistory(connection,portfolio,frame,parametric.History,ct,statistical:true):
                await ReplayHistory(connection,portfolio,frame,parametric.History,historyPlan,historyEvidence,ct);
            var selected=ParametricBumps(portfolio,history,parametric.FiniteDifference,ct);
            var pinnedConfigured=historyPlan is not null&&parametric.PriceSettings is not null;
            var compared=pinnedConfigured?body.Bumps.Select(b=>b with{Size=""}).ToImmutableArray():body.Bumps;
            if((pinnedConfigured||!body.Bumps.IsEmpty)&&JsonSerializer.Serialize(compared,RiskJobs.Json)!=JsonSerializer.Serialize(selected,RiskJobs.Json))
                throw new MarketDataException("risk_parametric_delta","A parametric request must shock its complete captured dated-factor universe in native coordinates.");
            if(!pinnedConfigured)body=body with{Bumps=selected};
        }
        else if(body.MonteCarlo is {} simulation)
        {
            if(!BookScope.Select(books,simulation.History.Scope.BookIds,simulation.History.Scope.PortfolioIds).Select(b=>b.Id("id")).Order().SequenceEqual(bookIds))
                throw new MarketDataException("risk_monte_carlo_scope","Calibration and current holdings must use the same complete book scope.");
            history=historyPlan is null?await BuildHistory(connection,portfolio,frame,simulation.History,ct,statistical:true):
                await ReplayHistory(connection,portfolio,frame,simulation.History,historyPlan,historyEvidence,ct);
            RequireMonteCarloWork(portfolio,history,simulation);
        }
        else if(body.Historical is {} historical)
        {
            if(!BookScope.Select(books,historical.History.Scope.BookIds,historical.History.Scope.PortfolioIds).Select(b=>b.Id("id")).Order().SequenceEqual(bookIds))
                throw new MarketDataException("risk_historical_scope","Historical samples and current holdings must have exactly the same book scope.");
            HistoricalRisk.Admit(portfolio.Factors.Length,0);
            history=historyPlan is null?await BuildHistory(connection,portfolio,frame,historical.History,ct):
                await ReplayHistory(connection,portfolio,frame,historical.History,historyPlan,historyEvidence,ct,historical:true);
        }
        else if(historyPlan is not null)throw new MarketDataException("risk_parametric_history","Only a statistical job may carry a retained calibration history.");
        var priceSettings=ImmutableArray<CurveRiskSettingsReceipt>.Empty;
        if(body.PriceSettings is {} configured)
        {
            if(body.Historical is not null||body.MonteCarlo is not null||body.Economic is not null)
                throw new MarketDataException("risk_settings","Select configured price settings only for an explicit price sensitivity request.");
            var selected=body.Joint is null?body.Bumps:body.Joint.Derivatives is {} derivatives?
                derivatives.Axes.Where(a=>a.Bump is not null).Select(a=>a.Bump!).ToImmutableArray():
                throw new MarketDataException("risk_settings","Configured settings size derivatives; stress scenarios retain their own explicit amounts.");
            if(selected.Any(b=>b.Size!=""||b.Convention!=ConnectedRiskBump.Convention))
                throw new MarketDataException("risk_settings","Configured factor selections leave size empty; put explicit sizes in the override list.");
            var settingsStress=(body.Stress.IsDefault?[]:body.Stress).Select(s=>new PortfolioCurveShift(CurveRiskAxes.Resolve(portfolio,s.Factor,ct),ExactDecimal.Parse(s.Size))).ToImmutableArray();
            var settingsVolResolver=new VolatilityShockResolver(database.Manifest.CatalogId,portfolio);
            var settingsVolStress=rawVolStress.Select(s=>settingsVolResolver.ResolveShift(s)).ToImmutableArray();
            priceSettings=await CurveRiskSettings.Resolve(database,connection,portfolio,frame.At,[..selected.Select(b=>CurveRiskAxes.Resolve(portfolio,b.Factor,ct))],
                configured,ct,settingsStress,settingsVolStress);
            var sizes=priceSettings.ToDictionary(r=>r.AxisId,r=>r.Size);
            CurveBumpRequest Compiled(CurveBumpRequest b)=>b with{Size=sizes[CurveRiskAxes.Resolve(portfolio,b.Factor,ct).Id]};
            PortfolioSensitivityAxisRequest CompiledAxis(PortfolioSensitivityAxisRequest axis)
            {
                if(axis.Bump is null)return axis;
                var receipt=priceSettings.Single(r=>r.AxisId==CurveRiskAxes.Resolve(portfolio,axis.Bump.Factor,ct).Id);
                return axis with{Bump=Compiled(axis.Bump),
                    DeltaTolerance=receipt.Stability is {} first?axis.DeltaTolerance with{Relative=first.First}:axis.DeltaTolerance,
                    GammaTolerance=receipt.Stability is {} second?axis.GammaTolerance with{Relative=second.Second}:axis.GammaTolerance};
            }
            body=body with{PriceSettings=null,Bumps=[..body.Bumps.Select(Compiled)],Joint=body.Joint is null?null:
                body.Joint with{Derivatives=body.Joint.Derivatives! with{Axes=[..body.Joint.Derivatives!.Axes.Select(CompiledAxis)]}}};
            if(body.Joint is {} compiledJoint)PortfolioJointRisk.Validate(compiledJoint);
        }
        var bumps=body.Bumps.Select(b=>
        {
            var axis=CurveRiskAxes.Resolve(portfolio,b.Factor,ct);var size=ExactDecimal.Parse(b.Size??"");
            if(b.Convention!=ConnectedRiskBump.Convention||size.CompareTo(default)<=0)
                throw new MarketDataException("risk_bump","Choose the explicit symmetric convention and a positive absolute bump.");
            return new PortfolioCurveBump(axis,size);
        }).ToImmutableArray();
        if(bumps.Select(b=>b.Axis.Id).Distinct().Count()!=bumps.Length)
            throw new MarketDataException("risk_bump","Select each exact factor once per risk run.");
        var stress=(body.Stress.IsDefault?ImmutableArray<CurveShiftRequest>.Empty:body.Stress).Select(s=>
        {
            var axis=CurveRiskAxes.Resolve(portfolio,s.Factor,ct);var size=ExactDecimal.Parse(s.Size??"");
            if(s.Convention!=CurveShift.ParentAdditive||size==default)
                throw new MarketDataException("risk_stress","Choose the explicit additive convention and a nonzero signed shift.");
            return new PortfolioCurveShift(axis,size);
        }).ToImmutableArray();
        var volResolver=new VolatilityShockResolver(database.Manifest.CatalogId,portfolio);
        var volBumps=rawVolBumps.Select(b=>volResolver.ResolveBump(b)).ToImmutableArray();
        if(volBumps.Select(b=>b.Id).Distinct(StringComparer.Ordinal).Count()!=volBumps.Length)
            throw new MarketDataException("risk_bump","Select each volatility target, slice or bucket, shock basis and parameter at most once.");
        VolatilityShockResolver.RequireNoCollinearity(volBumps);
        var volStress=rawVolStress.Select(s=>volResolver.ResolveShift(s)).ToImmutableArray();
        // A parametric request sizes its own bumps in trading ticks; the refusal is the bump report's.
        if(body.Parametric is null)
        {
            if(!bumps.IsEmpty)RequireTwoPriceSteps(portfolio,bumps,stress,volStress,ct);
            else if(!stress.IsEmpty||!volStress.IsEmpty)ValidateStressLayers(portfolio,stress,volStress,ct);
        }
        var historicalAxes=body.Historical is null&&body.MonteCarlo is null?ImmutableArray<PortfolioRiskAxis>.Empty:
            history!.Columns.Select(c=>CurveRiskAxes.Quote(portfolio,c.Mapping.Factor,ct)).ToImmutableArray();
        if(body.Historical is {} historicalSpec)
        {
            var factors=historicalAxes.Select(axis=>axis.Request).ToImmutableArray();
            if(!historicalSpec.Factors.IsDefault&&JsonSerializer.Serialize(historicalSpec.Factors,RiskJobs.Json)!=JsonSerializer.Serialize(factors,RiskJobs.Json))
                throw new MarketDataException("risk_historical_scope","Historical repricing must retain every captured native factor exactly once in history-column order.");
            body=body with{Historical=historicalSpec with{Factors=factors}};
        }
        MonteCarloGeneration? generation=null;
        if(body.MonteCarlo is {} completeSimulation)
        {
            var factors=historicalAxes.Select(axis=>axis.Request).ToImmutableArray();
            if(!completeSimulation.Factors.IsDefault&&JsonSerializer.Serialize(completeSimulation.Factors,RiskJobs.Json)!=JsonSerializer.Serialize(factors,RiskJobs.Json))
                throw new MarketDataException("risk_monte_carlo_scope","Monte Carlo must retain every captured factor exactly once in calibration-column order.");
            body=body with{MonteCarlo=completeSimulation with{Factors=factors}};
            generation=MonteCarloRisk.Generate(history!,completeSimulation.Policy,cancellation:ct);
            RiskReportEncoding.RequireSize(new{history,generation},retainedReport?RiskReportEncoding.MaximumBytes:30_000_000,ct);
        }
        var joint=generation is not null?ResolveMonteCarlo(generation,historicalAxes,ct):body.Historical is not null?ResolveHistorical(portfolio,history!,historicalAxes,ct):body.Joint is null?null:PortfolioJointRisk.Resolve(portfolio,body.Joint,volResolver,ct,stress,volStress);
        var comparisonBumps=ImmutableArray<PortfolioCurveBump>.Empty;
        if(body.Historical is {} completeHistorical)
        {
            RequireHistoricalWork(portfolio,history!,completeHistorical);
            if(completeHistorical.Comparison is {} comparison)
            {
                if(comparison.PriceSettings is {} comparisonSettings)
                {
                    if(historyPlan is not null&&retainedPriceSettings.IsDefaultOrEmpty)
                        throw new MarketDataException("risk_settings_receipt","Configured comparison derivatives require their admitted settings receipts.");
                    priceSettings=historyPlan is null?await CurveRiskSettings.Resolve(database,connection,portfolio,frame.At,historicalAxes,comparisonSettings,ct):retainedPriceSettings;
                    comparisonBumps=[..historicalAxes.Select(axis=>new PortfolioCurveBump(axis,
                        ExactDecimal.Parse(priceSettings.Single(r=>r.AxisId==axis.Id).Size)))];
                }
                else comparisonBumps=ParametricBumps(portfolio,history!,comparison.FiniteDifference,ct).Select(b=>
                    new PortfolioCurveBump(CurveRiskAxes.Resolve(portfolio,b.Factor,ct),ExactDecimal.Parse(b.Size))).ToImmutableArray();
            }
        }
        else if(body.MonteCarlo is null) // Simulation work was admitted before generation.
        {
            if(body.Parametric is not null)RequireParametricWork(portfolio,bumps);
            else if(joint is null)PortfolioValuation.RequireWork(portfolio,bumps,volBumps);
            else PortfolioJointCalculation.RequireWork(portfolio,joint,detail);
        }
        PreparedReportingFx? preparedReportingFx=null;
        var preparedFxBumps=ImmutableArray<FxBumpSpecification>.Empty;
        if(hasFxBumps&&body.ReportingFx is null&&body.FxValuation is null&&!PortfolioValuation.HasConnectedFxCurves(portfolio))
            throw new MarketDataException("fx_risk_input","Select an explicit reporting currency FX table, FX valuation table, or a portfolio with FX-converted custom curves before requesting FX bumps.");
        if(hasFxBumps&&body.FxBumps!.Value.Length>MaxFxBumps)
            throw new MarketDataException("fx_bump",$"Select at most {MaxFxBumps} FX sensitivity bumps per request.");
        var referenceMarkets=portfolio.Markets.Select(m=>m.Data).Append(data).ToImmutableArray();
        if(hasFxBumps)
        {
            var fxBumpRefRev=body.ReportingFx?.Currency.Revision
                ??(portfolio.InstrumentFxTablePin is {} ifxPin?new ReferenceRevision(ifxPin.ReferenceCatalogId,ifxPin.ReferenceRevisionId)
                :!portfolio.CustomCurveFxTablePins.IsEmpty?new ReferenceRevision(portfolio.CustomCurveFxTablePins[0].ReferenceCatalogId,portfolio.CustomCurveFxTablePins[0].ReferenceRevisionId)
                :data.ReferenceRevision);
            var fxBumpsBuilder=ImmutableArray.CreateBuilder<FxBumpSpecification>();
            foreach(var b in body.FxBumps!.Value)
            {
                if(b is null||string.IsNullOrWhiteSpace(b.BaseCurrency)||string.IsNullOrWhiteSpace(b.QuoteCurrency)||
                    string.IsNullOrWhiteSpace(b.Size)||string.IsNullOrWhiteSpace(b.Convention))
                    throw new MarketDataException("fx_bump","Supply valid base currency, quote currency, positive bump size and explicit bump convention for every FX bump.");
                ExactDecimal bumpSize;
                try{bumpSize=ExactDecimal.Parse(b.Size);}
                catch(Exception ex)when(ex is FormatException or OverflowException or ArgumentException)
                {throw new MarketDataException("fx_bump",$"Invalid FX bump size '{b.Size}'.");}
                DateOnly? valueDate=null;
                if(b.ValueDate is not null)
                {
                    if(!DateOnly.TryParseExact(b.ValueDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsedVd))
                        throw new MarketDataException("fx_bump",$"Supply FX bump valueDate as YYYY-MM-DD (got '{b.ValueDate}').");
                    valueDate=parsedVd;
                }
                var baseKey=new ReferenceKey(fxBumpRefRev,b.BaseCurrency);
                var quoteKey=new ReferenceKey(fxBumpRefRev,b.QuoteCurrency);
                _=RequireCurrency(referenceMarkets,baseKey,"fx_bump",$"FX bump currency '{b.BaseCurrency}' does not exist in the active reference revision.");
                _=RequireCurrency(referenceMarkets,quoteKey,"fx_bump",$"FX bump currency '{b.QuoteCurrency}' does not exist in the active reference revision.");
                fxBumpsBuilder.Add(new(baseKey,quoteKey,bumpSize,b.Convention,valueDate,b.SourceCode));
            }
            preparedFxBumps=fxBumpsBuilder.ToImmutable();
            FxPortfolioRisk.ValidateBumps(preparedFxBumps,fxBumpRefRev);
        }
        if(body.ReportingFx is {} fxSelection)
        {
            fxSelection.Require();
            if(fxSelection.Table is not {} tblSel)
                throw new MarketDataException("fx_reporting_selection","Portfolio risk FX reporting requires an explicit observed FX table revision.");
            FxObservedTable fxTable;
            Guid tableRevisionId;
            if(retained?.WorkerFxTables is {} workerFx)
            {
                if(workerFx.ReportingTable is not {} pinnedReporting||
                    pinnedReporting.Table.TableId!=tblSel.TableId||pinnedReporting.Table.Revision!=tblSel.Revision)
                    throw new MarketDataException("fx_bundle_missing","The selected FX table revision does not match the job's pinned reporting FX table.");
                fxTable=pinnedReporting.Table;
                tableRevisionId=pinnedReporting.TableRevisionId;
            }
            else
            {
                var rawTables=await FxWorkspaceStore.ReadRawTables(connection,database.Manifest.CatalogId,portfolio.Context.ContextId!.Value,ct);
                var rawTable=rawTables.FirstOrDefault(r=>r.Id("tableId")==tblSel.TableId&&r.GetProperty("revision").GetInt32()==tblSel.Revision);
                if(rawTable.ValueKind==JsonValueKind.Undefined)
                    throw new MarketDataException("fx_bundle_missing","The selected FX table revision is unavailable at this knowledge cutoff.");
                fxTable=FxWorkspaceStore.ParseObservedTable(database.Manifest.CatalogId,rawTable);
                tableRevisionId=rawTable.Id("id");
            }
            if(fxTable.ReferenceRevision!=fxSelection.Currency.Revision)
                throw new MarketDataException("fx_bundle","The selected FX table uses a different currency reference revision.");
            var paths=tblSel.Paths.ToImmutableDictionary(
                p=>p.Currency,
                p=>p.Legs.Select(l=>new FxTableLeg(new(fxSelection.Currency.Revision,l.BaseCurrency),new(fxSelection.Currency.Revision,l.QuoteCurrency),l.Inverse)).ToImmutableArray());
            var ccyLabel=RequireCurrency(referenceMarkets,fxSelection.Currency,"fx_reporting_selection",
                $"Reporting currency '{fxSelection.Currency.Code}' does not exist in the active reference revision.");
            preparedReportingFx=new(fxSelection,fxTable,tableRevisionId,paths,preparedFxBumps,ccyLabel,DateOnly.FromDateTime(frame.At.UtcDateTime),SchedulePreview.ParseAt(portfolio.Context.KnownAt));
        }
        var canonical=body with{
            Bumps=bumps.Select(b=>new CurveBumpRequest(b.Axis.Request,b.Size.ToString(),ConnectedRiskBump.Convention)).ToImmutableArray(),
            Stress=stress.Select(s=>new CurveShiftRequest(s.Axis.Request,s.Size.ToString(),CurveShift.ParentAdditive)).ToImmutableArray(),
            VolatilityBumps=volBumps.IsEmpty?null:volBumps.Select(b=>new VolSurfaceBumpRequest(b.Target.Request,b.Basis,b.Size.ToString(),b.Convention,b.Parameter)).ToImmutableArray(),
            VolatilityStress=volStress.IsEmpty?null:volStress.Select(s=>new VolSurfaceShiftRequest(s.Target.Request,s.Size.ToString(),s.Convention,s.Parameter)).ToImmutableArray(),
            Joint=body.Historical is null&&body.MonteCarlo is null?joint?.Request:null};
        return new(canonical,detail,bookIds,books,portfolio,bumps,stress,
            portfolio.Markets.Select(m=>(m.Data,m.Frame)).Concat(portfolio.OptionSourceMarkets)
                .Where(m=>m.Data.DefinitionRevision!=data.DefinitionRevision).ToImmutableArray())
            {Joint=joint,History=history,Simulation=generation,HistoricalAxes=historicalAxes,HistoricalComparisonBumps=comparisonBumps,PriceSettings=priceSettings,
             VolatilityBumps=volBumps,VolatilityStress=volStress,VolatilitySettings=volatilitySettings.ToImmutable(),RetainedReport=retainedReport,ReportingFx=preparedReportingFx,FxBumps=preparedFxBumps};
    }

    internal static object Calculate(Prepared prepared,CancellationToken ct)
    {
        var result=CalculateCore(prepared,ct);
        if(prepared.PriceSettings.IsEmpty&&prepared.VolatilitySettings.IsEmpty)return result;
        var wire=JsonSerializer.SerializeToNode(result,RiskJobs.Json)!.AsObject();
        if(!prepared.PriceSettings.IsEmpty)wire["priceSettings"]=JsonSerializer.SerializeToNode(new{version=CurveRiskSettingsSelection.Version1,factors=prepared.PriceSettings},RiskJobs.Json);
        if(!prepared.VolatilitySettings.IsEmpty)wire["volatilitySettings"]=JsonSerializer.SerializeToNode(new{version=VolatilityRiskSettingsSelection.Version1,factors=prepared.VolatilitySettings},RiskJobs.Json);
        return wire;
    }
    private static object CalculateCore(Prepared prepared,CancellationToken ct)
    {
        if(prepared.Request.Economic is not null)return CalculateEconomic(prepared,ct);
        RequireStaticMethod(prepared.Request,prepared.Portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts));
        if(prepared.Request.MonteCarlo is not null)return CalculateMonteCarlo(prepared,ct);
        if(prepared.Request.Historical is not null)return CalculateHistorical(prepared,ct);
        if(prepared.Request.Parametric is not null)return CalculateParametric(prepared,ct);
        if(prepared.Joint is not null)return CalculateJoint(prepared,ct);
        if(IsBinary64(prepared.Request.NumericalPolicy))return CalculateBinary64(prepared,ct);
        var trees=prepared.Portfolio.Options?.TreePrices??0;
        var run=PortfolioValuation.Calculate(prepared.Portfolio,prepared.Bumps,prepared.Stress,prepared.VolatilityBumps,prepared.VolatilityStress,prepared.Detail,ct);
        return PresentSensitivity(prepared,run,trees,ct);
    }
    private static object? BuildReportingCurrencyRisk(Prepared prepared,PortfolioValuationResult run,Func<Guid,string> bookName,
        Dictionary<FxShift,ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney>> shiftedNativeTotals,CancellationToken ct)
    {
        if(prepared.ReportingFx is not {} rfx)return null;
        var markets=prepared.Portfolio.Markets.Select(m=>m.Data).ToImmutableArray();
        var fxConnectedBase=rfx.Bumps.Length>0
            ?prepared.Portfolio.Markets.FirstOrDefault(m=>PortfolioValuation.HasFxRepricingSensitivity(m.Connected))?.Connected.Scenario
            :null;
        ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney> RepriceTotals(ConnectedScenario scenario)
        {
            var shift=scenario.FxShifts[0];
            if(!shiftedNativeTotals.TryGetValue(shift,out var evaluated))
                shiftedNativeTotals[shift]=evaluated=PortfolioValuation.EvaluateInFxShift(prepared.Portfolio,prepared.Stress,prepared.VolatilityStress,shift,ct);
            return evaluated;
        }
        var byMeasure=run.Totals.GroupBy(t=>t.Measure).OrderBy(g=>g.Key,StringComparer.Ordinal).Select(g=>
        {
            var inputs=g.Select(t=>new FxPortfolioPositionInput(
                Guid.Empty,Guid.Empty,t.BookId,t.Value,
                fxConnectedBase is null?null:scenario=>RepriceTotals(scenario).GetValueOrDefault((g.Key,t.BookId,t.Value.Currency),ExactMoney.Parse("0",t.Value.Currency)))).ToImmutableArray();
            var eval=FxPortfolioRisk.Evaluate(rfx.Selection.Currency,rfx.Table,rfx.Paths,rfx.ValuationDate,rfx.KnownAt,inputs,rfx.Bumps,
                baseScenario:fxConnectedBase,numericalPolicy:rfx.Selection.NumericalPolicy);
            object? SensValues(FxSensitivityValues? v)=>v is null?null:new
            {
                @base=v.Base.ToExactString(),up=v.Up.ToExactString(),down=v.Down.ToExactString(),
                upPnl=v.UpPnl.ToExactString(),downPnl=v.DownPnl.ToExactString(),
                delta=v.Delta.ToString(),gamma=v.Gamma.ToString(),
                display=new{@base=Displayed(v.Base),up=Displayed(v.Up),down=Displayed(v.Down),
                    upPnl=Displayed(v.UpPnl),downPnl=Displayed(v.DownPnl),delta=v.Delta.ToString(),gamma=v.Gamma.ToString()}
            };
            return new
            {
                measure=g.Key,
                measureLabel=MeasureLabel(g.Key),
                portfolioTotal=eval.PortfolioTotal?.ToExactString(),
                portfolioTotalDisplay=eval.PortfolioTotal is {} pt?Displayed(pt):null,
                portfolioUnavailableReason=eval.PortfolioUnavailableReason,
                books=eval.BookTotals.Select(b=>new
                {
                    b.BookId,book=bookName(b.BookId),
                    total=b.ReportingValue?.ToExactString(),
                    display=b.ReportingValue is {} bt?Displayed(bt):null,
                    b.UnavailableReason
                }),
                fxSensitivities=eval.FxSensitivities.Select(s=>new
                {
                    baseCurrency=s.Bump.BaseCurrency.Code,
                    quoteCurrency=s.Bump.QuoteCurrency.Code,
                    pair=$"{Currency(markets,s.Bump.BaseCurrency)}/{Currency(markets,s.Bump.QuoteCurrency)}",
                    bump=s.Bump.Size.ToString(),
                    convention=s.Bump.Convention,
                    portfolio=SensValues(s.Portfolio),
                    books=s.Books.Select(b=>new{b.BookId,book=bookName(b.BookId),values=SensValues(b.Values),b.UnavailableReason}),
                    s.UnavailableReason
                })
            };
        }).ToArray();
        return new
        {
            currency=rfx.Selection.Currency,
            currencyLabel=rfx.CurrencyLabel,
            tableId=rfx.Table.TableId,
            tableRevision=rfx.Table.Revision,
            tableCode=rfx.Table.Code,
            tableName=rfx.Table.Name,
            numericalPolicy=rfx.Selection.NumericalPolicy,
            measures=byMeasure
        };
    }
    private static object? BuildNativeFxRisk(Prepared prepared,PortfolioValuationResult run,Func<Guid,string> bookName,
        Func<ReferenceKey,string> cachedCurrency,
        Dictionary<FxShift,ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney>> shiftedNativeTotals,CancellationToken ct)
    {
        if(prepared.FxBumps.IsEmpty||!PortfolioValuation.HasConnectedFxCurves(prepared.Portfolio))return null;
        ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney> EvaluateShift(FxShift shift)
        {
            if(!shiftedNativeTotals.TryGetValue(shift,out var evaluated))
                shiftedNativeTotals[shift]=evaluated=PortfolioValuation.EvaluateInFxShift(prepared.Portfolio,prepared.Stress,prepared.VolatilityStress,shift,ct);
            return evaluated;
        }
        var orderedTotals=run.Totals
            .OrderBy(t=>t.Measure,StringComparer.Ordinal)
            .ThenBy(t=>t.BookId)
            .ThenBy(t=>t.Value.Currency.Code,StringComparer.Ordinal)
            .ToArray();
        return prepared.FxBumps.Select(bump=>
        {
            var shiftConv=bump.Convention==FxBumpSpecification.AbsoluteConvention?FxShift.ParentAdditive:FxShift.ParentMultiplicative;
            var upShift=new FxShift(bump.BaseCurrency,bump.QuoteCurrency,bump.Size,shiftConv){ValueDate=bump.ValueDate,SourceCode=bump.SourceCode};
            var downShift=new FxShift(bump.BaseCurrency,bump.QuoteCurrency,-bump.Size,shiftConv){ValueDate=bump.ValueDate,SourceCode=bump.SourceCode};
            ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney>? upTotals=null;
            ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney>? downTotals=null;
            string? unavailableReason=null;
            try
            {
                upTotals=EvaluateShift(upShift);
                downTotals=EvaluateShift(downShift);
            }
            catch(MarketDataException err) when(err.Code is "fx_rate_missing" or "fx_table_coverage" or "fx_path" or "scenario_fx" or "fx_factor")
            {
                unavailableReason=err.Message;
            }
            var totals=unavailableReason is not null?Array.Empty<object>():orderedTotals.Select(total=>
            {
                var key=(total.Measure,total.BookId,total.Value.Currency);
                var zero=ExactMoney.Parse("0",total.Value.Currency);
                var upVal=upTotals!.GetValueOrDefault(key,zero);
                var downVal=downTotals!.GetValueOrDefault(key,zero);
                var sens=FxPortfolioRisk.EvaluateSensitivity(total.Value,upVal,downVal,bump);
                return (object)new
                {
                    unassessedDays=total.UnassessedDays,
                    incomplete=total.Incomplete,
                    measure=total.Measure,
                    measureLabel=MeasureLabel(total.Measure),
                    bookId=total.BookId,
                    book=bookName(total.BookId),
                    currency=cachedCurrency(total.Value.Currency),
                    currencyReference=total.Value.Currency,
                    values=new
                    {
                        @base=sens.Base.ToExactString(),up=sens.Up.ToExactString(),down=sens.Down.ToExactString(),
                        upPnl=sens.UpPnl.ToExactString(),downPnl=sens.DownPnl.ToExactString(),
                        delta=sens.Delta.ToString(),gamma=sens.Gamma.ToString(),
                        display=new{@base=Displayed(sens.Base),up=Displayed(sens.Up),down=Displayed(sens.Down),
                            upPnl=Displayed(sens.UpPnl),downPnl=Displayed(sens.DownPnl),delta=sens.Delta.ToString(),gamma=sens.Gamma.ToString()}
                    }
                };
            }).ToArray();
            return new
            {
                baseCurrency=bump.BaseCurrency.Code,
                quoteCurrency=bump.QuoteCurrency.Code,
                pair=$"{cachedCurrency(bump.BaseCurrency)}/{cachedCurrency(bump.QuoteCurrency)}",
                bump=bump.Size.ToString(),
                convention=bump.Convention,
                valueDate=bump.ValueDate?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                sourceCode=bump.SourceCode,
                unavailableReason,
                totals
            };
        }).ToArray();
    }
    private static object PresentSensitivity(Prepared prepared,PortfolioValuationResult run,int trees,CancellationToken ct=default)
    {
        var optionWork=prepared.Portfolio.OptionWork is {} work?work with{ScenarioTreePrices=prepared.Portfolio.Options!.TreePrices-trees}:null;
        var dynamics=ResultVolatilityDynamics(prepared.Request,prepared.Portfolio);
        var markets=prepared.Portfolio.Markets.Select(m=>m.Data).ToImmutableArray();
        var currencyMarkets=prepared.Portfolio.OpeningScope is {} open?markets.Add(open.Data):markets;
        var positions=run.Positions.ToDictionary(p=>(p.Owner,p.BindingId));
        var bookNames=prepared.Books.ToDictionary(b=>b.Id("id"),b=>b.Text("name"));
        var axesById=run.Factors.ToDictionary(f=>f.Axis.Id,f=>f.Axis);
        var totalsByKey=run.Totals.ToDictionary(t=>(t.Measure,t.BookId,t.Value.Currency));
        var riskByFactor=run.Risk.ToLookup(r=>r.Factor);
        var holdingRiskByFactor=run.HoldingRisk.ToLookup(r=>r.Factor);
        var volRiskByFactor=run.VolatilityRisk.ToLookup(r=>r.Factor);
        var volHoldingRiskByFactor=run.VolatilityHoldingRisk.ToLookup(r=>r.Factor);
        var contractsByKey=prepared.Bumps.IsEmpty?new Dictionary<ContractKey,MarketContract>():markets.SelectMany(m=>m.Contracts).ToDictionary(c=>c.Key);
        var currencyCache=new Dictionary<ReferenceKey,string>();
        var unitCache=new Dictionary<PriceUnit,string>();
        var shiftedNativeTotals=new Dictionary<FxShift,ImmutableDictionary<(string Measure,Guid BookId,ReferenceKey Currency),ExactMoney>>();
        string Book(Guid id)=>bookNames[id];
        string CachedCurrency(ReferenceKey key)=>currencyCache.TryGetValue(key,out var code)?code:currencyCache[key]=Currency(currencyMarkets,key);
        string CachedUnit(PriceUnit unit)=>unitCache.TryGetValue(unit,out var label)?label:unitCache[unit]=Unit(markets,unit);
        object Amounts(ExactDealRiskValues value,Func<ExactMoney,string> format)=>new{
            @base=format(value.Base),up=format(value.Up),down=format(value.Down),upPnl=format(value.UpPnl),downPnl=format(value.DownPnl),
            delta=format(value.Delta.Value),gamma=format(value.Gamma.Value)};
        object Values(ExactDealRiskValues v)
        {
            var ccy=CachedCurrency(v.Base.Currency);
            return new{
                @base=v.Base.ToExactString(),up=v.Up.ToExactString(),down=v.Down.ToExactString(),upPnl=v.UpPnl.ToExactString(),downPnl=v.DownPnl.ToExactString(),
                delta=v.Delta.Value.ToExactString(),gamma=v.Gamma.Value.ToExactString(),display=Amounts(v,Displayed),
                currency=ccy,currencyReference=v.Base.Currency,
                deltaUnit=$"{ccy} / ({CachedUnit(v.Delta.Unit.Factor)})",
                gammaUnit=$"{ccy} / ({CachedUnit(v.Gamma.Unit.Factor)})²"};
        }
        object VolValues(ExactVolatilityRiskValues v,PortfolioVolSurfaceBump bump)
        {
            var ccy=CachedCurrency(v.Base.Currency);
            if(bump.Basis==ConnectedVolatilityBump.ModelParameterBasis)
            {
                var spec=bump.ParameterSpec!;
                return new{
                    @base=v.Base.ToExactString(),up=v.Up.ToExactString(),down=v.Down.ToExactString(),upPnl=v.UpPnl.ToExactString(),downPnl=v.DownPnl.ToExactString(),
                    sensitivity=v.Sensitivity.Value.ToExactString(),
                    display=new{@base=Displayed(v.Base),up=Displayed(v.Up),down=Displayed(v.Down),upPnl=Displayed(v.UpPnl),downPnl=Displayed(v.DownPnl),sensitivity=Displayed(v.Sensitivity.Value)},
                    currency=ccy,currencyReference=v.Base.Currency,sensitivityUnit=$"{ccy} / {spec.UnitLabelSuffix}"};
            }
            return bump.Basis==VolSurfaceShockDefault.Relative
                ?new{
                    @base=v.Base.ToExactString(),up=v.Up.ToExactString(),down=v.Down.ToExactString(),upPnl=v.UpPnl.ToExactString(),downPnl=v.DownPnl.ToExactString(),
                    relativeVega=v.Sensitivity.Value.ToExactString(),
                    display=new{@base=Displayed(v.Base),up=Displayed(v.Up),down=Displayed(v.Down),upPnl=Displayed(v.UpPnl),downPnl=Displayed(v.DownPnl),relativeVega=Displayed(v.Sensitivity.Value)},
                    currency=ccy,currencyReference=v.Base.Currency,relativeVegaUnit=$"{ccy} / 1% vol"}
                :new{
                    @base=v.Base.ToExactString(),up=v.Up.ToExactString(),down=v.Down.ToExactString(),upPnl=v.UpPnl.ToExactString(),downPnl=v.DownPnl.ToExactString(),
                    vega=v.Sensitivity.Value.ToExactString(),
                    display=new{@base=Displayed(v.Base),up=Displayed(v.Up),down=Displayed(v.Down),upPnl=Displayed(v.UpPnl),downPnl=Displayed(v.DownPnl),vega=Displayed(v.Sensitivity.Value)},
                    currency=ccy,currencyReference=v.Base.Currency,vegaUnit=$"{ccy} / vol pt"};
        }
        return new{run.UnassessedDays,run.Incomplete,detail=run.Detail.ToString(),tradeIds=prepared.Request.TradeIds,convention=Convention,numericalPolicy=RiskEngine.ExactNumericalPolicy,
            engineVersion=RiskJobs.EngineVersion,displayPolicy=new{implementation="risk_decimal_display_v1",decimalPlaces=12,tieRule="to_even"},
            run.Work,run.SnapshotId,run.ConnectedScenarios,scenario=Scenario(prepared),heldInstruments=run.Positions.Select(p=>(p.DefinitionRevisionId,p.InstrumentId)).Distinct().Count(),
            excludedPositions=prepared.Portfolio.Excluded,
            // Options: each series' calibration receipt, the policy that holds it in every scenario, and how many held positions are in the intrinsic mode.
            scenarioPolicy=prepared.Portfolio.Options is null?null:prepared.Portfolio.Policy.FuturesOptions!.ScenarioPolicy,
            volatilityDynamics=dynamics,
            deltaMeasure=dynamics is null?null:VolSurfaceDynamics.DeltaMeasure(dynamics),
            gammaMeasure=dynamics is null?null:VolSurfaceDynamics.GammaMeasure(dynamics),
            optionCalibrations=prepared.Portfolio.OptionCalibrations,optionWork,
            fallbackPositions=prepared.Portfolio.OptionModes.Values.Count(OpenEtrm.MarketData.Options.ImpliedVolatility.IsFallback),
            projectionPolicies=ProjectionPolicyReceipts.For(run.ModelContracts),
            ppaMeasures=run.PpaMeasures,inputs=new{pricingPolicy=run.Policy,ppaReceipts=run.PpaReceipts.Select(PpaPortfolio.Receipt),markets=prepared.Portfolio.Markets.Select(m=>new{definitions=m.Snapshot.Definitions,
                snapshotId=m.Snapshot.Id,m.Snapshot.ValuationAt,m.Snapshot.MarketCutoff,curveNumericalPolicy=CurveModel.NumericalPolicy,
                selectionPolicy=m.Snapshot.SelectionPolicy.ToString(),observations=m.Snapshot.Selections.Select(s=>new{s.Input,s.Observation.Key,
                    s.Observation.Series,s.Observation.Source,role=s.Observation.Role.ToString(),state=s.Observation.State.ToString(),
                    s.Observation.ObservedAt,value=s.Observation.Value.ToString()})}),positions=run.Positions,discountInputs=DiscountEvidenceProjection.Create(run.DiscountInputs,"risk_discount_evidence"),instantDiscountInputs=DiscountEvidenceProjection.CreateInstant(run.InstantDiscountInputs,"risk_discount_evidence"),connectedMarkets=prepared.Portfolio.ConnectedMarkets},
            modelContracts=run.ModelContracts.Select(c=>new{c.Id,c.ModelVersion,c.Dependencies,c.Quantity,c.Currency,c.ScheduleIdentity,c.SettlementProjections}),
            reportingCurrencyRisk=BuildReportingCurrencyRisk(prepared,run,Book,shiftedNativeTotals,ct),
            fxRisk=BuildNativeFxRisk(prepared,run,Book,CachedCurrency,shiftedNativeTotals,ct),
            factors=prepared.Bumps.Select(b=>new{
                factor=Factor(axesById[b.Axis.Id],contractsByKey,CachedUnit),
                bump=b.Size.ToString(),bumpConvention=ConnectedRiskBump.Convention,
                totals=riskByFactor[b.Axis.Id].Select(r=>
                {
                    var total=totalsByKey[(r.Measure,r.BookId,r.Currency)];
                    return new{unassessedDays=total.UnassessedDays,incomplete=total.Incomplete,r.Measure,measureLabel=MeasureLabel(r.Measure),r.BookId,book=Book(r.BookId),
                        values=Values(new(total.Value,r.Up,r.Down,r.UpPnl,r.DownPnl,r.Delta,r.Gamma))};
                }),
                positions=holdingRiskByFactor[b.Axis.Id].Select(r=>
                {
                    var p=r.Position;var evidence=positions[(p.Owner,p.BindingId)];
                    var position=JsonSerializer.SerializeToNode(new{p.UnassessedDays,p.Incomplete,p.Owner,p.TradeId,p.BindingId,p.BookId,book=Book(p.BookId),p.ValuationId,evidence.TradeReference,
                        evidence.InstrumentReference,evidence.InstrumentType,r.Measure,measureLabel=MeasureLabel(r.Measure),values=Values(p.Values)},RiskJobs.Json)!.AsObject();
                    // A started-delivery gas position reports its named components, which sum to its values, under the same scenarios.
                    if(!p.Components.IsEmpty)position["components"]=JsonSerializer.SerializeToNode(p.Components.ToDictionary(c=>c.Name,c=>new{
                        @base=c.Base.ToExactString(),up=c.Up.ToExactString(),down=c.Down.ToExactString()}),RiskJobs.Json);
                    if(!p.Entries.IsEmpty)position["entries"]=JsonSerializer.SerializeToNode(p.Entries.Select(e=>new{
                        e.Slot,e.UnassessedDays,e.Incomplete,e.MissingAssessments,e.UpMissingAssessments,e.DownMissingAssessments,@base=e.Base.ToExactString(),up=e.Up.ToExactString(),down=e.Down.ToExactString()}),RiskJobs.Json);
                    if(p.QuantitySwing is {} swing)
                        position["swingRights"]=JsonSerializer.SerializeToNode(new{@base=new[]{SwingRightReport.FromValue(swing.Base)},
                            up=new[]{SwingRightReport.FromValue(swing.Up)},down=new[]{SwingRightReport.FromValue(swing.Down)}},RiskJobs.Json);
                    if(p.GroupValues is {} groups)
                        position["groups"]=JsonSerializer.SerializeToNode(new{@base=groups.Base.Select(ExerciseGroupReport.FromValue),
                            up=groups.Up.Select(ExerciseGroupReport.FromValue),down=groups.Down.Select(ExerciseGroupReport.FromValue)},RiskJobs.Json);
                    if(!p.ExerciseGroups.IsEmpty)
                        position["exerciseContributions"]=JsonSerializer.SerializeToNode(p.ExerciseGroups.Select(g=>new{
                            g.Group.Right,g.Group.From,g.Group.To,@base=g.Base.ToExactString(),up=g.Up.ToExactString(),down=g.Down.ToExactString()}),RiskJobs.Json);
                    // An option position states the calibration mode it was valued in; no other position has one.
                    if(prepared.Portfolio.OptionModes.TryGetValue((p.TradeId,p.BindingId),out var mode))position["calibrationMode"]=mode;
                    return position;
                })}),
            volatilityFactors=prepared.VolatilityBumps.Select(b=>
            {
                var spec=b.ParameterSpec;
                var productName=b.Target.IsCurveVol?(string?)null:OptionProductName(markets,b.Target.Product!);
                var curveName=b.Target.IsCurveVol?CurveName(markets,b.Target.DefinitionRevisionId,b.Target.Curve!):null;
                var baseLabel=b.Target.IsCurveVol
                    ?(curveName==b.Target.Curve?curveName!:$"{curveName} ({b.Target.Curve})")
                    :$"{productName} ({b.Target.Product!.Code})";
                var label=b.Target.BucketMonth is {} bm
                    ?$"{baseLabel} — {bm.ToString("MMM yyyy",CultureInfo.InvariantCulture)}"
                    :baseLabel;
                return new{
                    id=b.Id,
                    kind=b.Target.IsCurveVol?PortfolioVolSurfaceTarget.CurveVolKind:"listed_surface",
                    label,
                    target=b.Target.Request,
                    surfaceRevisionId=b.Target.SurfaceRevisionId,
                    productCode=b.Target.IsCurveVol?(string?)null:b.Target.Product!.Code,
                    productName,
                    curveCode=b.Target.Curve,
                    curveName,
                    bucketMonth=b.Target.BucketMonth?.ToString("yyyy-MM",CultureInfo.InvariantCulture),
                    bucketLabel=b.Target.BucketMonth?.ToString("MMM yyyy",CultureInfo.InvariantCulture),
                    slice=b.Target.Slice is { } sl?new{expiryAt=sl.ExpiryAt.ToUniversalTime(),underlyingCode=sl.UnderlyingCode,label=SliceLabel(sl)}:null,
                    basis=b.Basis,
                    measure=b.Measure,
                    measureLabel=spec?.MeasureLabel??(b.Basis==VolSurfaceShockDefault.Relative?"Relative vega":"Vega"),
                    modelParameter=b.Parameter,
                    modelParameterLabel=spec?.Label,
                    bump=b.Size.ToString(),
                    bumpConvention=b.Convention,
                    totals=volRiskByFactor[b.Id].Select(r=>
                    {
                        var total=totalsByKey[(r.Measure,r.BookId,r.Currency)];
                        return new{unassessedDays=total.UnassessedDays,incomplete=total.Incomplete,r.Measure,measureLabel=MeasureLabel(r.Measure),r.BookId,book=Book(r.BookId),
                            values=VolValues(new(total.Value,r.Up,r.Down,r.UpPnl,r.DownPnl,r.Sensitivity),b)};
                    }),
                    positions=volHoldingRiskByFactor[b.Id].Select(r=>
                    {
                        var p=r.Position;var evidence=positions[(p.Owner,p.BindingId)];
                        var position=JsonSerializer.SerializeToNode(new{p.UnassessedDays,p.Incomplete,p.Owner,p.TradeId,p.BindingId,p.BookId,book=Book(p.BookId),p.ValuationId,evidence.TradeReference,
                            evidence.InstrumentReference,evidence.InstrumentType,r.Measure,measureLabel=MeasureLabel(r.Measure),values=VolValues(p.Values,b)},RiskJobs.Json)!.AsObject();
                        if(prepared.Portfolio.OptionModes.TryGetValue((p.TradeId,p.BindingId),out var mode))position["calibrationMode"]=mode;
                        return position;
                    })};
            })};
    }

    private static string OptionProductName(ImmutableArray<PreviewData> markets,VolSurfaceProductRef product)
    {
        var market=markets.FirstOrDefault(m=>m.ReferenceRevision.CatalogId==product.ReferenceCatalogId&&m.ReferenceRevision.RevisionId==product.ReferenceRevisionId);
        if(market is not null&&market.References.TryGetValue("futures_option_products",out var rows)&&
            rows.FirstOrDefault(r=>r.Text("code")==product.Code) is {ValueKind:JsonValueKind.Object} found&&
            found.TryGetProperty("name",out var name)&&name.ValueKind==JsonValueKind.String)
            return name.GetString()!;
        return product.Code;
    }

    private static string Displayed(ExactMoney value)=>value.Format(Display);
    private static string MeasureLabel(string measure)=>measure switch{
        PortfolioValuation.FuturesMeasure=>"Futures execution P&L",PortfolioValuation.SwapMeasure=>"Present value",PortfolioValuation.PpaMeasure=>"Value excluding overdue cash",
        FuturesMarginPortfolio.Measure=>"Futures remaining value",
        CrudePositions.Measure=>"Crude contractual PV",LngPositions.Measure=>"LNG contractual PV",FuturesOptionPositions.Measure=>FuturesOptionPositions.MeasureLabel,
        OperatingPositions.Measure=>OperatingPositions.MeasureLabel,OperatingPositions.ExtrinsicMeasure=>OperatingPositions.ExtrinsicMeasureLabel,OperatingPositions.BatteryExtrinsicMeasure=>OperatingPositions.BatteryExtrinsicMeasureLabel,
        RecPositions.Measure=>"Certificate contractual PV",HeatRateCallPositions.Measure=>HeatRateCallPositions.MeasureLabel,
        GasStoragePositions.Measure=>GasStoragePositions.MeasureLabel,GasStoragePositions.ExtrinsicMeasure=>GasStoragePositions.ExtrinsicMeasureLabel,
        IsoFtrPositions.Measure=>IsoFtrPositions.MeasureLabel,
        IsoFtrOptionPositions.Measure=>IsoFtrOptionPositions.MeasureLabel,
        IsoArrPositions.Measure=>IsoArrPositions.MeasureLabel,
        IsoVirtualPositions.Measure=>IsoVirtualPositions.MeasureLabel,
        GasPositions.Measure=>"Gas contractual PV",GasPositions.LifecycleMeasure=>"Gas "+GasPositions.LifecycleLabel.ToLowerInvariant(),
        GasParkLoanTicket.Measure=>"Remaining scheduled plan PV",GasOwnedPortfolio.Measure=>"Independent gas holdings and cash PV",
        GasParkCustodyTicket.Measure=>GasParkCustodyTicketStore.MeasureLabel,
        GasTransportFinancialTicket.Measure=>GasTransportFinancialTicketStore.MeasureLabel,
        GasOwnedPortfolio.ProfileMeasure=>"Independent gas holdings and saved principal cash PV",
        FxTradePositions.ForwardMeasure=>"FX forward PV",
        FxTradePositions.SwapMeasure=>"FX swap PV",
        _=>throw new MarketDataException("valuation_measure","The report requires an explicit valuation measure label.")};
    private static string Currency(ImmutableArray<PreviewData> markets,ReferenceKey key)=>Reference(markets,"currencies",key).Text("display_code");
    private static string RequireCurrency(ImmutableArray<PreviewData> markets,ReferenceKey key,string code,string message)
    {
        var market=markets.FirstOrDefault(m=>m.ReferenceRevision==key.Revision);
        if(market is null||!market.References.TryGetValue("currencies",out var rows))
            throw new MarketDataException(code,message);
        var row=rows.SingleOrDefault(r=>r.Text("code")==key.Code);
        if(row.ValueKind==JsonValueKind.Undefined)
            throw new MarketDataException(code,message);
        return row.Text("display_code");
    }
    private static JsonElement Reference(ImmutableArray<PreviewData> markets,string table,ReferenceKey key)=>
        markets.First(m=>m.ReferenceRevision==key.Revision).References[table].Single(r=>r.Text("code")==key.Code);
    private static string Unit(ImmutableArray<PreviewData> markets,PriceUnit unit)
    {
        var quantity=Reference(markets,"quantity_specifications",unit.Quantity);
        var symbol=markets.First(m=>m.ReferenceRevision==unit.Quantity.Revision).References["units"].Single(u=>u.Text("code")==quantity.Text("unit_code")).Text("symbol");
        return Presentation.PriceUnitLabel.Format(unit,Currency(markets,unit.Currency),symbol);
    }
    private static object Target(ImmutableArray<PreviewData> markets,PortfolioRiskAxis axis,CurveShockSizing.ShockDefaultOffer shockDefault)=>new{
        axis.Id,axis.Label,coordinate=CurveRiskAxes.Coordinate(axis.Coordinate),kind=axis.Request.Target.Kind,
        unit=Unit(markets,axis.Unit),priceUnit=PriceUnitReference(axis.Unit),factor=axis.Request,shockDefault};
    // The exact price unit a size is saved against, in the shape a definition's sizes name it.
    private static object PriceUnitReference(PriceUnit unit)=>new{unit.Currency,unit.Quantity,multiplier=unit.Multiplier.ToString()};
    private static object Factor(ImmutableArray<PreviewData> markets,PortfolioRiskAxis axis)
    {
        var quote=axis.Quote;
        var contract=quote is null?null:markets.SelectMany(m=>m.Contracts).Single(c=>c.Key==quote.Contract);
        return Factor(axis,contract,Unit(markets,axis.Unit));
    }
    private static object Factor(PortfolioRiskAxis axis,Dictionary<ContractKey,MarketContract> contractsByKey,Func<PriceUnit,string> unitFormat)
    {
        var quote=axis.Quote;
        var contract=quote is null?null:contractsByKey[quote.Contract];
        return Factor(axis,contract,unitFormat(axis.Unit));
    }
    private static object Factor(PortfolioRiskAxis axis,MarketContract? contract,string unit)
    {
        var quote=axis.Quote;
        return new{axis.Id,axis.Label,coordinate=CurveRiskAxes.Coordinate(axis.Coordinate),kind=axis.Request.Target.Kind,
            factor=axis.Request,seriesId=quote?.Input.Series.Id,quote=quote?.Quote.Code,unit,
            priceUnit=PriceUnitReference(axis.Unit),curves=new[]{axis.Target.Curve.Code},
            contractId=contract?.Key.Id,deliveryFrom=contract?.DeliveryFrom.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),deliveryTo=contract?.DeliveryTo.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            value=quote?.BaseValue.ToString(),observation=quote?.Observation,source=quote?.Source,role=quote?.Role.ToString()};
    }
    private static object Scenario(Prepared prepared)
    {
        string Digest(object value)=>Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,RiskJobs.Json)));
        var id=Digest(new{version="portfolio_curve_scenario_v1",markets=prepared.Portfolio.Markets.OrderBy(m=>m.Data.DefinitionRevision.RevisionId)
            .Select(m=>new{m.Data.DefinitionRevision,Id=m.ScenarioId})});
        string? parent=null;
        foreach(var shift in prepared.Stress){parent=id;id=Digest(new{version="portfolio_curve_scenario_v1",parent,shift});}
        foreach(var shift in prepared.VolatilityStress){parent=id;id=Digest(new{version="portfolio_curve_scenario_v1",parent,volShift=shift});}
        var depth=prepared.Stress.Length+prepared.VolatilityStress.Length;
        var stress=prepared.Request.Stress.IsDefault?ImmutableArray<CurveShiftRequest>.Empty:prepared.Request.Stress;
        if(prepared.VolatilityStress.IsEmpty)
            return new{id,parentId=parent,depth,isBase=depth==0,convention=CurveShift.ParentAdditive,stress};
        return new{id,parentId=parent,depth,isBase=false,convention=CurveShift.ParentAdditive,stress,
            volatilityStress=prepared.Request.VolatilityStress!.Value};
    }
}
