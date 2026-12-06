using System.Collections.Immutable;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioVolatilityShiftRequest(Guid InputId,string Size,string Convention);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioScenarioRequest(string Id,string Label,ImmutableArray<CurveShiftRequest> Shifts,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<PortfolioVolatilityShiftRequest> Volatility=default,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<VolSurfaceShiftRequest> SurfaceVolatility=default);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioScenarioSetRequest(string Id,string Version,string Convention,ImmutableArray<PortfolioScenarioRequest> Scenarios);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RiskToleranceRequest(string Absolute,string Relative);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioSensitivityAxisRequest(string Id,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CurveBumpRequest? Bump,
    RiskToleranceRequest DeltaTolerance,RiskToleranceRequest GammaTolerance,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] VolSurfaceBumpRequest? VolatilityBump=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioMixedSensitivityRequest(string Id,string FirstAxis,string SecondAxis,RiskToleranceRequest Tolerance);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioFiniteDifferenceRequest(string Convention,ImmutableArray<PortfolioSensitivityAxisRequest> Axes,ImmutableArray<PortfolioMixedSensitivityRequest> Mixed);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PortfolioJointRiskRequest(string Convention,PortfolioScenarioSetRequest? Scenarios,PortfolioFiniteDifferenceRequest? Derivatives)
{
    public const string Version1="portfolio_joint_risk_v1";
}

internal static class PortfolioJointRisk
{
    internal const int MaxScenarios=32,MaxShifts=16;
    private static readonly ExactDecimal One=ExactDecimal.Parse("1");
    private static readonly ExactDecimal Two=ExactDecimal.Parse("2");
    private static readonly ExactDecimal Ten=ExactDecimal.Parse("10");
    private static readonly ExactDecimal NegOne=ExactDecimal.Parse("-1");

    internal static ExactFiniteDifferenceEstimate SumEstimates(IEnumerable<ExactFiniteDifferenceEstimate> estimates,FiniteDifferenceTolerance tolerance)
    {
        var values=estimates.ToArray();
        if(values.Length==0)throw Invalid();
        return RiskEngine.AssessFiniteDifference(values.Select(v=>v.Half).Aggregate((a,b)=>a.Add(b)),
            values.Select(v=>v.Nominal).Aggregate((a,b)=>a.Add(b)),values.Select(v=>v.Double).Aggregate((a,b)=>a.Add(b)),tolerance);
    }
    internal sealed record Sample(string Id,string Label,ImmutableArray<PortfolioCurveShift> Shifts)
    {
        internal ImmutableArray<VolatilityShift> Volatility{get;init;}=[];
        internal ImmutableArray<PortfolioVolSurfaceShift> SurfaceVolatility{get;init;}=[];
    }
    internal sealed record Axis(string Id,PortfolioCurveBump? Bump,FiniteDifferenceTolerance DeltaTolerance,FiniteDifferenceTolerance GammaTolerance)
    {
        internal PortfolioVolSurfaceBump? VolatilityBump{get;init;}
        internal bool IsVolatility=>VolatilityBump is not null;
    }
    internal sealed record Resolved(PortfolioJointRiskRequest Request,ImmutableArray<Sample> Samples,ImmutableArray<Axis> Axes,
        ImmutableArray<ConnectedMixedSensitivity> Mixed)
    {
        internal bool Scenarios=>Request.Scenarios is not null;
        internal int ChildCount=>Scenarios?Samples.Length:ConnectedFiniteDifferenceRequest.CountSamples(Axes.Length,Mixed.Length);
        internal IEnumerable<PortfolioRiskAxis> Factors=>Samples.SelectMany(s=>s.Shifts).Select(s=>s.Axis).Concat(Axes.Where(a=>a.Bump is not null).Select(a=>a.Bump!.Axis));
        internal int VolatilityFactorCount=>Samples.SelectMany(s=>s.SurfaceVolatility).Select(s=>s.Target.Id)
            .Concat(Axes.Where(a=>a.VolatilityBump is not null).Select(a=>a.VolatilityBump!.Id))
            .Distinct(StringComparer.Ordinal).Count();
    }
    private static MarketDataException Invalid()=>new("risk_joint_contract","Choose one versioned named scenario set or selected derivative request with explicit bounded shifts, axes and nonnegative tolerances.");
    private static bool Name(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=128;
    private static ExactDecimal Number(string? value)
    {
        try{return ExactDecimal.Parse(value??"");}
        catch(Exception error)when(error is MarketDataException or FormatException or OverflowException or ArgumentException){throw Invalid();}
    }
    private static FiniteDifferenceTolerance Tolerance(RiskToleranceRequest? value)
    {
        if(value is null)throw Invalid();
        var absolute=Number(value.Absolute);var relative=Number(value.Relative);
        if(absolute.CompareTo(default)<0||relative.CompareTo(default)<0)throw Invalid();
        return new(absolute,relative);
    }
    internal static void Validate(PortfolioJointRiskRequest request,bool configuredPrices=false,bool configuredVolatility=false)
    {
        if(request is null||request.Convention!=PortfolioJointRiskRequest.Version1||(request.Scenarios is null)==(request.Derivatives is null))throw Invalid();
        if(request.Scenarios is {} set)
        {
            if(!Name(set.Id)||!Name(set.Version)||set.Convention!=ConnectedRiskScenarioSet.Independent||set.Scenarios.IsDefaultOrEmpty||
                set.Scenarios.Length>MaxScenarios||set.Scenarios.Any(s=>s is null||!Name(s.Id)||string.IsNullOrWhiteSpace(s.Label)||s.Label.Length>160||
                    s.Shifts.IsDefault||s.Shifts.Length+(s.Volatility.IsDefault?0:s.Volatility.Length)+(s.SurfaceVolatility.IsDefault?0:s.SurfaceVolatility.Length) is <1 or >MaxShifts)||
                set.Scenarios.Select(s=>s.Id).Distinct(StringComparer.Ordinal).Count()!=set.Scenarios.Length)throw Invalid();
            foreach(var sample in set.Scenarios.Where(s=>!s.Volatility.IsDefault))
                if(sample.Volatility.Any(v=>v is null||v.InputId==Guid.Empty||Number(v.Size)==default||
                    v.Convention is not(VolatilityShift.ParentAdditive or VolatilityShift.ParentMultiplicative)||
                    v.Convention==VolatilityShift.ParentMultiplicative&&Number(v.Size).CompareTo(NegOne)<=0)||
                    sample.Volatility.DistinctBy(v=>v.InputId).Count()!=sample.Volatility.Length)throw Invalid();
            foreach(var sample in set.Scenarios.Where(s=>!s.SurfaceVolatility.IsDefault))
            {
                if(sample.SurfaceVolatility.Length>MaxShifts)throw Invalid();
                foreach(var sv in sample.SurfaceVolatility)
                {
                    if(sv?.Target is null||Number(sv.Size)==default)throw Invalid();
                    if(sv.Convention==VolatilityShift.ModelParameterAdditive)
                    {
                        if(sv.Target.Kind==PortfolioVolSurfaceTarget.CurveVolKind||string.IsNullOrWhiteSpace(sv.Parameter))throw Invalid();
                    }
                    else if(sv.Parameter is not null||!(sv.Convention==VolatilityShift.ParentAdditive||
                        sv.Convention==VolatilityShift.ParentMultiplicative&&Number(sv.Size).CompareTo(NegOne)>0))throw Invalid();
                }
            }
            foreach(var shift in set.Scenarios.SelectMany(s=>s.Shifts))
                if(shift?.Factor?.Target is null||shift.Convention!=CurveShift.ParentAdditive||Number(shift.Size)==default)throw Invalid();
        }
        else
        {
            var derivatives=request.Derivatives!;
            if(derivatives.Convention!=ConnectedFiniteDifferenceRequest.HalfNominalDouble||derivatives.Axes.IsDefaultOrEmpty||
                derivatives.Axes.Length>RiskEngine.MaxSensitivityAxes||derivatives.Mixed.IsDefault||derivatives.Mixed.Length>RiskEngine.MaxMixedSensitivities||
                derivatives.Axes.Any(a=>a is null||!Name(a.Id)||(a.Bump is null)==(a.VolatilityBump is null))||
                derivatives.Axes.Select(a=>a.Id).Distinct(StringComparer.Ordinal).Count()!=derivatives.Axes.Length||
                derivatives.Mixed.Any(p=>p is null||!Name(p.Id))||derivatives.Mixed.Select(p=>p.Id).Distinct(StringComparer.Ordinal).Count()!=derivatives.Mixed.Length)throw Invalid();
            foreach(var axis in derivatives.Axes)
            {
                if(axis.Bump is {} bump)
                {
                    if(bump.Factor?.Target is null||bump.Convention!=ConnectedRiskBump.Convention)throw Invalid();
                    if(!(configuredPrices&&bump.Size==""))try
                    {
                        var step=Number(bump.Size);
                        if(step.CompareTo(default)<=0)throw Invalid();
                        _=step.DivideExact(Two);_=step*Two;
                    }
                    catch(MarketDataException){throw Invalid();}
                }
                else
                {
                    var vb=axis.VolatilityBump!;
                    if(vb.Target is null)throw Invalid();
                    var configured=configuredVolatility&&vb.Settings is{Version:VolatilityRiskSettingsSelection.Version1,Selection:"configured"};
                    ExactDecimal? doubled=null;
                    if(configured){if(vb.Size!=""||vb.Parameter is not null)throw Invalid();}
                    else
                    {
                        var step=Number(vb.Size);
                        if(step.CompareTo(default)<=0)throw Invalid();
                        try{_=step.DivideExact(Two);doubled=step*Two;}
                        catch(MarketDataException){throw Invalid();}
                    }
                    if(vb.Basis==ConnectedVolatilityBump.ModelParameterBasis)
                    {
                        if(configured||vb.Target.Kind==PortfolioVolSurfaceTarget.CurveVolKind||vb.Convention!=ConnectedVolatilityBump.ModelParameterConvention||
                            string.IsNullOrWhiteSpace(vb.Parameter)||doubled!.Value.CompareTo(Ten)>=0)throw Invalid();
                    }
                    else if(vb.Parameter is not null||doubled is {} twice&&twice.CompareTo(One)>=0||
                        !(vb.Basis==VolSurfaceShockDefault.Absolute&&vb.Convention==ConnectedVolatilityBump.AbsoluteConvention||
                          vb.Basis==VolSurfaceShockDefault.Relative&&vb.Convention==ConnectedVolatilityBump.RelativeConvention))throw Invalid();
                }
                _=Tolerance(axis.DeltaTolerance);_=Tolerance(axis.GammaTolerance);
            }
            var ids=derivatives.Axes.Select(a=>a.Id).ToHashSet(StringComparer.Ordinal);
            var pairs=new HashSet<(string,string)>();
            foreach(var pair in derivatives.Mixed)
            {
                _=Tolerance(pair.Tolerance);
                if(pair.FirstAxis==pair.SecondAxis||!ids.Contains(pair.FirstAxis??"")||!ids.Contains(pair.SecondAxis??"")||
                    !pairs.Add(string.CompareOrdinal(pair.FirstAxis,pair.SecondAxis)<0?(pair.FirstAxis!,pair.SecondAxis!):(pair.SecondAxis!,pair.FirstAxis!)))throw Invalid();
            }
        }
    }
    internal static Resolved Resolve(PortfolioValuation.Prepared portfolio,PortfolioJointRiskRequest request,CancellationToken ct,
        ImmutableArray<PortfolioCurveShift> stress=default,ImmutableArray<PortfolioVolSurfaceShift> volatilityStress=default)=>
        Resolve(portfolio,request,new(portfolio.Markets.FirstOrDefault()?.Snapshot.Definitions.CatalogId??Guid.Empty,portfolio),ct,stress,volatilityStress);

    internal static Resolved Resolve(PortfolioValuation.Prepared portfolio,PortfolioJointRiskRequest request,
        PortfolioRiskPreview.VolatilityShockResolver volResolver,CancellationToken ct,
        ImmutableArray<PortfolioCurveShift> stress=default,ImmutableArray<PortfolioVolSurfaceShift> volatilityStress=default)
    {
        Validate(request);
        PortfolioCurveShift Shift(CurveShiftRequest shift)=>new(CurveRiskAxes.Resolve(portfolio,shift.Factor,ct),Number(shift.Size));
        PortfolioCurveBump Bump(CurveBumpRequest bump)=>new(CurveRiskAxes.Resolve(portfolio,bump.Factor,ct),Number(bump.Size));
        RiskToleranceRequest Wire(FiniteDifferenceTolerance tolerance)=>new(tolerance.Absolute.ToString(),tolerance.Relative.ToString());
        if(request.Scenarios is {} set)
        {
            var inputs=portfolio.Markets.SelectMany(m=>m.Connected.UnitContracts.SelectMany(c=>c.Volatility.Select(v=>(Market:m,Input:v)))).ToLookup(x=>x.Input.Id);
            var samples=set.Scenarios.Select(s=>
            {
                var surfaceVols=s.SurfaceVolatility.IsDefault?ImmutableArray<PortfolioVolSurfaceShift>.Empty:
                    [..s.SurfaceVolatility.Select(sv=>volResolver.ResolveShift(sv,"risk_joint_contract"))];
                if(surfaceVols.Select(sv=>(sv.Target.Id,sv.Convention,sv.Parameter??"")).Distinct().Count()!=surfaceVols.Length)throw Invalid();
                return new Sample(s.Id,s.Label,[..s.Shifts.Select(Shift)])
                {
                    Volatility=s.Volatility.IsDefault?[]:[..s.Volatility.Select(v=>new VolatilityShift(v.InputId,Number(v.Size),v.Convention))],
                    SurfaceVolatility=surfaceVols
                };
            }).ToImmutableArray();
            var hasSticky=portfolio.Markets.Any(m=>m.Connected.Scenario.VolatilityDynamics==VolSurfaceDynamics.StickyMoneynessModel);
            var hasSurfaceVol=samples.Any(s=>!s.SurfaceVolatility.IsEmpty);
            var parentMarkets=!hasSticky&&volatilityStress.IsDefaultOrEmpty&&!hasSurfaceVol?null:portfolio.Markets.ToDictionary(m=>m.Snapshot.Definitions,m=>
            {
                var connected=m.Connected;
                if(!stress.IsDefaultOrEmpty)
                    foreach(var layer in stress)
                        if(CurveRiskAxes.InMarket(layer.Axis,m,ct) is {} axis)
                            connected=RiskEngine.WithShifts(connected,[new(axis.Coordinate,axis.Target,axis.Unit,layer.Size,CurveShift.ParentAdditive)],ct);
                if(!volatilityStress.IsDefaultOrEmpty)
                    foreach(var layer in volatilityStress)
                        if(VolatilityApplies(connected,m.Snapshot.Definitions.RevisionId,layer.Target))
                            connected=RiskEngine.WithLayer(connected,[],null,[layer.ToShift()],ct);
                return connected;
            });
            foreach(var sample in samples)RequireDisjoint(portfolio,sample.Shifts.Select(x=>x.Axis));
            foreach(var sample in samples)
            {
                var volByMarket=new Dictionary<DefinitionRevision,List<(OpenEtrm.MarketData.Trading.VolatilityInput Input,VolatilityShift Shift)>>();
                foreach(var shift in sample.Volatility)
                {
                    if(inputs[shift.InputId].Distinct().ToArray() is not [var found])throw Invalid();
                    if(!volByMarket.TryGetValue(found.Market.Snapshot.Definitions,out var list))
                        volByMarket[found.Market.Snapshot.Definitions]=list=[];
                    list.Add((found.Input,shift));
                }
                foreach(var market in portfolio.Markets)
                {
                    var sticky=market.Connected.Scenario.VolatilityDynamics==VolSurfaceDynamics.StickyMoneynessModel;
                    var localVols=volByMarket.TryGetValue(market.Snapshot.Definitions,out var list)?list:null;
                    var localSurfaceVols=sample.SurfaceVolatility
                        .Where(sv=>VolatilityApplies(market.Connected,market.Snapshot.Definitions.RevisionId,sv.Target))
                        .Select(sv=>sv.ToShift()).ToImmutableArray();
                    if(!sticky&&localVols is null&&localSurfaceVols.IsEmpty)continue;
                    var localShifts=sample.Shifts.Select(x=>CurveRiskAxes.InMarket(x.Axis,market,ct) is {} axis
                        ?new CurveShift(axis.Coordinate,axis.Target,axis.Unit,x.Size,CurveShift.ParentAdditive):null).OfType<CurveShift>().ToImmutableArray();
                    if(localShifts.IsEmpty&&localVols is null&&localSurfaceVols.IsEmpty)continue;
                    if(parentMarkets is not null)
                    {
                        var sampleParent=parentMarkets[market.Snapshot.Definitions];
                        var volShifts=ImmutableArray.CreateBuilder<VolatilityShift>();
                        if(localVols is not null)volShifts.AddRange(localVols.Select(x=>x.Shift));
                        volShifts.AddRange(localSurfaceVols);
                        _=RiskEngine.WithLayer(sampleParent,localShifts,null,volShifts.ToImmutable(),ct);
                    }
                    else if(localVols is not null)
                        foreach(var (volInput,shift) in localVols)volInput.RequireShift(shift.Size,shift.Convention);
                }
            }
            var canonical=set with{Scenarios=[..samples.Select(s=>new PortfolioScenarioRequest(s.Id,s.Label,
                [..s.Shifts.Select(x=>new CurveShiftRequest(x.Axis.Request,x.Size.ToString(),CurveShift.ParentAdditive))],
                s.Volatility.IsEmpty?default:[..s.Volatility.Select(v=>new PortfolioVolatilityShiftRequest(v.InputId,v.Size.ToString(),v.Convention))],
                s.SurfaceVolatility.IsEmpty?default:[..s.SurfaceVolatility.Select(sv=>new VolSurfaceShiftRequest(sv.Target.Request,sv.Size.ToString(),sv.Convention,sv.Parameter))]))]};
            return new(request with{Scenarios=canonical},samples,[],[]);
        }
        var input=request.Derivatives!;
        var axes=input.Axes.Select(a=>a.Bump is not null
            ?new Axis(a.Id,Bump(a.Bump),Tolerance(a.DeltaTolerance),Tolerance(a.GammaTolerance))
            :new Axis(a.Id,null,Tolerance(a.DeltaTolerance),Tolerance(a.GammaTolerance))
                {VolatilityBump=volResolver.ResolveBump(a.VolatilityBump!,requireHalfNominalDouble:true,invalidCode:"risk_joint_contract")})
            .ToImmutableArray();
        var mixed=input.Mixed.Select(p=>new ConnectedMixedSensitivity(p.Id,p.FirstAxis,p.SecondAxis,Tolerance(p.Tolerance))).ToImmutableArray();
        var byId=axes.ToDictionary(a=>a.Id,StringComparer.Ordinal);
        var priceAxes=axes.Where(a=>a.Bump is not null).ToArray();
        var volAxes=axes.Where(a=>a.VolatilityBump is not null).ToArray();
        if(priceAxes.Select(a=>a.Bump!.Axis.Id).Distinct().Count()!=priceAxes.Length)throw Invalid();
        if(volAxes.Select(a=>a.VolatilityBump!.Id).Distinct(StringComparer.Ordinal).Count()!=volAxes.Length)throw Invalid();
        PortfolioRiskPreview.VolatilityShockResolver.RequireNoCollinearity(volAxes.Select(a=>a.VolatilityBump!));
        foreach(var pair in mixed)
        {
            var first=byId[pair.FirstAxis];var second=byId[pair.SecondAxis];
            if(!first.IsVolatility&&!second.IsVolatility)
                RequireDisjoint(portfolio,[first.Bump!.Axis,second.Bump!.Axis]);
            else if(first.IsVolatility&&second.IsVolatility)
                RequireVolatilityDisjoint(volResolver,first.VolatilityBump!.Target,second.VolatilityBump!.Target);
        }
        var canonicalDerivatives=input with{Axes=[..axes.Select(a=>a.Bump is {} cb
            ?new PortfolioSensitivityAxisRequest(a.Id,new(cb.Axis.Request,cb.Size.ToString(),ConnectedRiskBump.Convention),Wire(a.DeltaTolerance),Wire(a.GammaTolerance))
            :new PortfolioSensitivityAxisRequest(a.Id,null,Wire(a.DeltaTolerance),Wire(a.GammaTolerance),
                new(a.VolatilityBump!.Target.Request,a.VolatilityBump.Basis,a.VolatilityBump.Size.ToString(),a.VolatilityBump.Convention,a.VolatilityBump.Parameter)))],
            Mixed=[..mixed.Select(p=>new PortfolioMixedSensitivityRequest(p.Id,p.FirstAxis,p.SecondAxis,Wire(p.Tolerance)))]};
        return new(request with{Derivatives=canonicalDerivatives},[],axes,mixed);
    }

    internal static bool VolatilityApplies(PreparedConnectedPortfolioRisk connected,Guid definitionRevisionId,PortfolioVolSurfaceTarget target)
    {
        if(target.DefinitionRevisionId!=definitionRevisionId)return false;
        var declared=connected.UnitContracts.SelectMany(c=>c.Volatility).Where(v=>v.SurfaceId==target.SurfaceRevisionId);
        if(target.BucketMonth is {} bm)return declared.Any(v=>v.BucketMonth==bm);
        if(target.Slice is {} sl)return declared.Any(v=>v.Transport?.Slice is {} vs&&
            vs.ExpiryAt.ToUniversalTime()==sl.ExpiryAt.ToUniversalTime()&&vs.UnderlyingCode==sl.UnderlyingCode);
        return declared.Any();
    }

    private static void RequireVolatilityDisjoint(PortfolioRiskPreview.VolatilityShockResolver resolver,PortfolioVolSurfaceTarget first,PortfolioVolSurfaceTarget second)
    {
        if(first.SurfaceRevisionId==second.SurfaceRevisionId&&
            (first.Slice is null||second.Slice is null||first.Slice==second.Slice)&&
            (first.BucketMonth is null||second.BucketMonth is null||first.BucketMonth==second.BucketMonth))
            throw Invalid();
        var a=resolver.TouchedInputIds(first);
        var b=resolver.TouchedInputIds(second);
        if(a.Overlaps(b))throw Invalid();
    }

    private static void RequireDisjoint(PortfolioValuation.Prepared portfolio,IEnumerable<PortfolioRiskAxis> axes)
    {
        var used=new HashSet<(DefinitionRevision,int)>();
        foreach(var axis in axes)
        {
            var plan=portfolio.Markets.Single(m=>m.Snapshot.Definitions==axis.Market).Connected.Scenario.Plan;
            foreach(var node in axis.Points.Select(plan.IndexOf).Distinct())
                if(!used.Add((axis.Market,node)))throw Invalid();
        }
    }
}
