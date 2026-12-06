using System.Collections.Immutable;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;

namespace OpenEtrm.MarketData.Risk;

public sealed record ScenarioFactorUnit(string Dimension,PriceUnit? Price)
{
    public static ScenarioFactorUnit ForPrice(PriceUnit price)=>new("price",price);
    public static ScenarioFactorUnit AnnualizedVolatility{get;}=new("annualized_decimal_volatility",null);
    public static ScenarioFactorUnit AnnualZeroRate{get;}=new("annual_decimal_zero_rate",null);
    public static ScenarioFactorUnit RelativeVolatility{get;}=new("relative_annualized_volatility",null);
    public static ScenarioFactorUnit VolatilitySlope{get;}=new("annualized_decimal_volatility_per_log_moneyness",null);
    public static ScenarioFactorUnit VolatilityCurvature{get;}=new("annualized_decimal_volatility_per_log_moneyness_sq",null);
}
internal readonly record struct SensitivityCoordinate(string Family,int Node,Guid Input,CurveKey? Curve=null);

// Axes produce typed edits. Sampling, PV, differentiation and stability are shared.
public abstract record SensitivityInput
{
    public abstract ExactDecimal Size{get;}
    public abstract ScenarioFactorUnit Unit{get;}
    internal abstract bool Valid{get;}
    internal abstract HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation);
    internal abstract (ImmutableArray<CurveShift> Prices,ImmutableArray<VolatilityShift> Volatility) Edits(ExactDecimal size);
    internal virtual ImmutableArray<ParallelRateShift> RateEdits(ExactDecimal size)=>[];
    public static implicit operator SensitivityInput(ConnectedRiskBump bump)=>new PriceSensitivityInput(bump);
}
public sealed record ParallelRateSensitivityInput(CurveKey Curve,ExactDecimal BumpSize,string Policy):SensitivityInput
{
    public override ExactDecimal Size=>BumpSize;
    public override ScenarioFactorUnit Unit=>ScenarioFactorUnit.AnnualZeroRate;
    internal override bool Valid=>Policy==ParallelRateShift.Convention&&Size.CompareTo(default)>0&&
        Curve.Revision.CatalogId!=Guid.Empty&&Curve.Revision.RevisionId!=Guid.Empty&&!string.IsNullOrWhiteSpace(Curve.Code);
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!prepared.ParallelRateInputs)throw new MarketDataException("risk_rate_inputs","Admit the complete parallel rate input contract before sampling.");
        if(!prepared.Contracts.SelectMany(g=>g).SelectMany(c=>c.DiscountInputs)
            .Any(d=>prepared.Market.Discount(d).RateDefinition?.Curve==Curve))
            throw new MarketDataException("risk_dependency","The yield curve is outside the declared discount input closure.");
        return [new("rate",0,Guid.Empty,Curve)];
    }
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>([],[]);
    internal override ImmutableArray<ParallelRateShift> RateEdits(ExactDecimal size)=>[new(Curve,size,ParallelRateShift.Convention)];
}
public sealed record PriceSensitivityInput(ConnectedRiskBump Bump):SensitivityInput
{
    public override ExactDecimal Size=>Bump.Size;
    public override ScenarioFactorUnit Unit=>ScenarioFactorUnit.ForPrice(Bump.Unit);
    internal override bool Valid=>Bump is not null&&Bump.Target is not null&&Bump.Unit is not null&&Bump.Size.CompareTo(default)>0&&Bump.ConventionId==ConnectedRiskBump.Convention;
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)=>
        prepared.Scenario.ResolveTarget(Bump.Coordinate,Bump.Target,cancellation).Select(p=>new SensitivityCoordinate("price",prepared.Scenario.Plan.IndexOf(p.Key),Guid.Empty)).ToHashSet();
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>
        ([new(Bump.Coordinate,Bump.Target,Bump.Unit,size,CurveShift.ParentAdditive)],[]);
}
public sealed record VolatilityWeight(Guid InputId,ExactDecimal Weight);
public sealed record VolatilitySensitivityInput(ImmutableArray<VolatilityWeight> Targets,ExactDecimal BumpSize,string Policy):SensitivityInput
{
    public const string Convention="weighted_annualized_volatility_axis_v1";
    public override ExactDecimal Size=>BumpSize;
    public override ScenarioFactorUnit Unit=>ScenarioFactorUnit.AnnualizedVolatility;
    internal override bool Valid=>Policy==Convention&&Size.CompareTo(default)>0&&!Targets.IsDefaultOrEmpty&&
        Targets.Length<=RiskEngine.MaxJointScenarioShifts&&Targets.All(t=>t is not null&&t.InputId!=Guid.Empty&&t.Weight!=default)&&
        Targets.Select(t=>t.InputId).Distinct().Count()==Targets.Length;
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        var declared=prepared.Contracts.SelectMany(g=>g).SelectMany(c=>c.Volatility).Select(v=>v.Id).ToHashSet();
        if(Targets.Any(t=>!declared.Contains(t.InputId)))throw new MarketDataException("risk_dependency","The selected volatility axis is outside the declared input closure.");
        cancellation.ThrowIfCancellationRequested();
        return Targets.Select(t=>new SensitivityCoordinate("volatility",0,t.InputId)).ToHashSet();
    }
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>
        ([],[..Targets.Select(t=>new VolatilityShift(t.InputId,size*t.Weight,VolatilityShift.ParentAdditive))]);
}
public sealed record ParallelVolatilitySensitivityInput(Guid SurfaceId,ExactDecimal BumpSize,string Basis,string Policy):SensitivityInput
{
    public const string Convention="parallel_volatility_surface_axis_v1";
    private static readonly ExactDecimal Half=ExactDecimal.Parse("0.5");
    private static readonly ExactDecimal One=ExactDecimal.Parse("1");
    public SurfaceSliceKey? Slice{get;init;}
    public DateOnly? BucketMonth{get;init;}
    public override ExactDecimal Size=>BumpSize;
    public override ScenarioFactorUnit Unit=>Basis==VolSurfaceShockDefault.Relative
        ?ScenarioFactorUnit.RelativeVolatility:ScenarioFactorUnit.AnnualizedVolatility;
    internal override bool Valid=>Policy==Convention&&SurfaceId!=Guid.Empty&&Size.CompareTo(default)>0&&
        (Slice is null||!string.IsNullOrWhiteSpace(Slice.UnderlyingCode))&&
        (BucketMonth is null||Slice is null&&BucketMonth.Value!=default&&BucketMonth.Value.Day==1&&BucketMonth.Value>=new DateOnly(1901,1,1)&&BucketMonth.Value<new DateOnly(2200,1,1))&&
        (Basis==VolSurfaceShockDefault.Absolute&&Size.CompareTo(One)<0||
         Basis==VolSurfaceShockDefault.Relative&&Size.CompareTo(Half)<0);
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        var matching=prepared.Contracts.SelectMany(g=>g).SelectMany(c=>c.Volatility)
            .Where(v=>v.SurfaceId==SurfaceId&&(Slice is null||v.Transport?.Slice==Slice)&&(BucketMonth is null||v.BucketMonth==BucketMonth))
            .Select(v=>v.Id).Distinct().ToArray();
        if(matching.Length==0)throw new MarketDataException("risk_dependency","The selected volatility surface axis is outside the declared input closure.");
        cancellation.ThrowIfCancellationRequested();
        return matching.Select(id=>new SensitivityCoordinate("volatility",0,id)).ToHashSet();
    }
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>
        ([],[new VolatilityShift(SurfaceId,size,Basis==VolSurfaceShockDefault.Relative
            ?VolatilityShift.ParentMultiplicative:VolatilityShift.ParentAdditive){ParallelSurface=true,Slice=Slice,BucketMonth=BucketMonth}]);
}
public sealed record ModelParameterVolatilitySensitivityInput(Guid SurfaceId,string ModelId,string Parameter,ExactDecimal BumpSize,string Policy):SensitivityInput
{
    public const string Convention="model_parameter_volatility_axis_v1";
    public SurfaceSliceKey? Slice{get;init;}
    public override ExactDecimal Size=>BumpSize;
    public override ScenarioFactorUnit Unit=>VolModels.Require(ModelId).RequireParameter(Parameter).FactorUnit;
    internal override bool Valid
    {
        get
        {
            if(Policy!=Convention||SurfaceId==Guid.Empty||Size.CompareTo(default)<=0||
                Slice is not null&&string.IsNullOrWhiteSpace(Slice.UnderlyingCode))return false;
            try
            {
                var spec=VolModels.Require(ModelId).RequireParameter(Parameter);
                return (Size+Size).CompareTo(spec.MaxBumpSize)<0;
            }
            catch(MarketDataException){return false;}
        }
    }
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        var matching=prepared.Contracts.SelectMany(g=>g).SelectMany(c=>c.Volatility)
            .Where(v=>v.SurfaceId==SurfaceId&&(Slice is null||v.Transport?.Slice==Slice))
            .Select(v=>v.Id).Distinct().ToArray();
        if(matching.Length==0)throw new MarketDataException("risk_dependency","The selected volatility surface parameter axis is outside the declared input closure.");
        cancellation.ThrowIfCancellationRequested();
        return matching.Select(id=>new SensitivityCoordinate("volatility",0,id)).ToHashSet();
    }
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>
        ([],[new VolatilityShift(SurfaceId,size,VolatilityShift.ModelParameterAdditive){ParallelSurface=true,Slice=Slice,ModelParameter=Parameter}]);
}
public sealed record RelativeVolatilitySensitivityInput(Guid InputId,ExactDecimal BumpSize,string Policy):SensitivityInput
{
    public const string Convention="single_relative_annualized_volatility_axis_v1";
    private static readonly ExactDecimal Half=ExactDecimal.Parse("0.5");
    public override ExactDecimal Size=>BumpSize;
    public override ScenarioFactorUnit Unit=>ScenarioFactorUnit.RelativeVolatility;
    internal override bool Valid=>Policy==Convention&&InputId!=Guid.Empty&&Size.CompareTo(default)>0&&Size.CompareTo(Half)<0;
    internal override HashSet<SensitivityCoordinate> Coordinates(PreparedConnectedPortfolioRisk prepared,CancellationToken cancellation)
    {
        var declared=prepared.Contracts.SelectMany(g=>g).SelectMany(c=>c.Volatility).Select(v=>v.Id).ToHashSet();
        if(!declared.Contains(InputId))throw new MarketDataException("risk_dependency","The selected volatility axis is outside the declared input closure.");
        cancellation.ThrowIfCancellationRequested();
        return [new SensitivityCoordinate("volatility",0,InputId)];
    }
    internal override (ImmutableArray<CurveShift>,ImmutableArray<VolatilityShift>) Edits(ExactDecimal size)=>
        ([],[new VolatilityShift(InputId,size,VolatilityShift.ParentMultiplicative)]);
}
