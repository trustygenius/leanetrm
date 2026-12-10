using OpenEtrm.Shared.Calculation;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.MarketData.Trading;
using System.Collections.Immutable;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData.CustomCurves;

namespace OpenEtrm.MarketData.Calculation;

public sealed record VolatilityShift(Guid InputId,ExactDecimal Size,string Convention)
{
    public const string ParentAdditive="absolute_annualized_volatility_parent_additive_v1";
    public const string ParentMultiplicative="relative_annualized_volatility_parent_multiplicative_v1";
    public const string ModelParameterAdditive="model_parameter_volatility_parent_additive_v1";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ParallelSurface{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Options.SurfaceSliceKey? Slice{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? BucketMonth{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelParameter{get;init;}
}

public sealed record FxShift(ReferenceKey BaseCurrency,ReferenceKey QuoteCurrency,ExactDecimal Size,string Convention)
{
    public const string ParentAdditive="absolute_fx_rate_parent_additive_v1";
    public const string ParentMultiplicative="relative_fx_rate_parent_multiplicative_v1";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? ValueDate{get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceCode{get;init;}
}

public enum CurveShockCoordinate { MarketQuote=1, ComputedOutput }
public abstract record CurveShockTarget(CurveKey Curve);
public sealed record ParallelCurveTarget(CurveKey Curve) : CurveShockTarget(Curve);
public sealed record ContractCurveTarget(CurveKey Curve,ContractKey Contract) : CurveShockTarget(Curve);
public sealed record PointCurveTarget(CurveKey Curve,ImmutableArray<Guid> Points) : CurveShockTarget(Curve);
public sealed record DeliveryBucketCurveTarget(CurveKey Curve,DateOnly From,DateOnly To,string Convention) : CurveShockTarget(Curve)
{
    public const string WholeDelivery="whole_point_delivery_contained_half_open_v1";
}
public sealed record CurveShift(CurveShockCoordinate Coordinate,CurveShockTarget Target,PriceUnit Unit,ExactDecimal Size,string Convention)
{
    public const string ParentAdditive="absolute_curve_coordinate_parent_additive_v1";
}
public sealed record ResolvedCurveShift(CurveShockCoordinate Coordinate,CurvePointKey Point,int Node,PriceUnit Unit,
    ExactDecimal Size,InputKey? Input,ObservationKey? Observation);

// A market scenario owns only its overlays and completed changed results. The
// immutable graph, exact context, definitions and target indexes are shared.
public sealed class ConnectedScenario
{
    private const string IdentityVersion="valuation_input_scenario_v2";
    private static readonly ExactDecimal NegativeOne=ExactDecimal.Parse("-1");
    private readonly GraphSession<ExactUnitPrice> session;
    private readonly TargetIndex targets;
    private readonly bool hasVolatilityShifts;
    private readonly bool hasFxShifts;
    public ConnectedCurvePlan Plan{get;}
    public string Id{get;}
    public string? ParentId{get;}
    internal ConnectedScenario? Parent{get;}
    public int Depth=>Parent is null?0:Parent.Depth+1;
    public ClockChange? Clock {get;}
    public ImmutableArray<VolatilityShift> VolatilityShifts{get;}
    public ImmutableArray<ParallelRateShift> RateShifts{get;}
    public bool HasRateShifts=>!RateShifts.IsEmpty||Parent?.HasRateShifts==true;
    public ExactDecimal RateOffset(CurveKey curve)=>(Parent?.RateOffset(curve)??default)+RateShifts.Where(r=>r.Curve==curve).Aggregate(default(ExactDecimal),(sum,r)=>sum+r.Size);
    public ImmutableArray<FxShift> FxShifts{get;}
    public string? VolatilityDynamics{get;}
    internal bool HasVolatilityShifts=>hasVolatilityShifts;
    public bool HasFxShifts=>hasFxShifts;
    public ExactDecimal VolatilityOffset(Guid id)
    {
        if(VolatilityDynamics==Options.VolSurfaceDynamics.StickyMoneynessModel)
            throw Error("scenario_volatility","Use ApplyVolatility when sticky-moneyness volatility dynamics is active.");
        if(VolatilityShifts.Any(v=>v.ParallelSurface||v.Convention!=VolatilityShift.ParentAdditive||v.Slice is not null||v.BucketMonth is not null||v.ModelParameter is not null))
            throw Error("scenario_volatility","Use ApplyVolatility when multiplicative, parallel-surface, slice, bucket or model-parameter volatility shifts are present.");
        return (Parent?.VolatilityOffset(id)??default)+
            VolatilityShifts.Where(v=>v.InputId==id).Aggregate(default(ExactDecimal),(sum,v)=>sum+v.Size);
    }
    // Applies all matching FX shifts sequentially from root to leaf in exact rational arithmetic.
    // Shifts on an inverse pair (Quote/Base) invert before and after shifting so S_{B/A}' = 1 / S_{A/B}' remains arbitrage-free.
    internal bool SameFxScenario(ConnectedScenario other)
    {
        if(ReferenceEquals(this,other))return true;
        if(!hasFxShifts&&!other.hasFxShifts)return true;
        var a=CollectFxShifts();
        var b=other.CollectFxShifts();
        return a.Count==b.Count&&a.SequenceEqual(b);
    }
    private List<FxShift> CollectFxShifts()
    {
        var chain=new List<ConnectedScenario>();
        for(var current=this;current is not null&&current.hasFxShifts;current=current.Parent)
            if(!current.FxShifts.IsEmpty)chain.Add(current);
        var flat=new List<FxShift>();
        for(var i=chain.Count-1;i>=0;i--)flat.AddRange(chain[i].FxShifts);
        return flat;
    }
    public SignedRatio ApplyFxRate(ReferenceKey baseCurrency,ReferenceKey quoteCurrency,SignedRatio baseRate,DateOnly? valueDate=null,string? sourceCode=null)
    {
        if(baseRate.Numerator<=0||baseRate.Denominator<=0)
            throw Error("fx_factor","Base FX rate must be strictly positive.");
        if(!hasFxShifts)return baseRate;
        var chain=new List<ConnectedScenario>(Depth);
        for(var current=this;current is not null&&current.hasFxShifts;current=current.Parent)
            if(!current.FxShifts.IsEmpty)chain.Add(current);
        return ApplyFxChain(chain,baseCurrency,quoteCurrency,baseRate,valueDate,sourceCode);
    }
    internal static SignedRatio ApplyFxChain(IReadOnlyList<ConnectedScenario> chain,ReferenceKey baseCurrency,ReferenceKey quoteCurrency,SignedRatio baseRate,DateOnly? valueDate,string? sourceCode)
    {
        var value=Fx.FxReportingNumerics.Require(baseRate);
        for(var i=chain.Count-1;i>=0;i--)
        {
            FxShift? matched=null;
            var inverseMatch=false;
            foreach(var shift in chain[i].FxShifts)
            {
                if(shift.SourceCode is not null&&!string.Equals(shift.SourceCode,sourceCode,StringComparison.Ordinal))continue;
                if(shift.ValueDate is {} vd&&vd!=valueDate)continue;
                var direct=shift.BaseCurrency==baseCurrency&&shift.QuoteCurrency==quoteCurrency;
                var inverse=shift.BaseCurrency==quoteCurrency&&shift.QuoteCurrency==baseCurrency;
                if(!direct&&!inverse)continue;
                if(matched is not null)
                    throw Error("scenario_fx","A layer cannot shift the same FX currency pair twice; use an explicit nested layer.");
                matched=shift;
                inverseMatch=inverse;
            }
            if(matched is null)continue;
            var working=inverseMatch?Fx.FxReportingNumerics.Divide(new(1,1),value):value;
            var size=new SignedRatio(matched.Size.ScaledValue,ExactDecimal.WorkingScale);
            working=matched.Convention switch
            {
                FxShift.ParentAdditive=>Fx.FxReportingNumerics.Require(working+size),
                FxShift.ParentMultiplicative=>Fx.FxReportingNumerics.Multiply(working,new SignedRatio(1,1)+size),
                _=>throw Error("scenario_fx","Unsupported FX shift convention.")
            };
            if(working.Numerator<=0)
                throw Error("scenario_fx","A shifted FX rate must remain strictly positive.");
            value=inverseMatch?Fx.FxReportingNumerics.Divide(new(1,1),working):working;
        }
        return value;
    }
    // Applies sticky-moneyness smooth smile transport (when selected, scoped to surface-backed listed/ATM sources)
    // followed by all matching direct, parallel-surface, per-slice, per-month bucket, and model-parameter volatility shifts
    // sequentially from root to leaf in exact rational arithmetic without intermediate rounding.
    public SignedRatio ApplyVolatility(VolatilityInput input)=>ApplyVolatility(input,null);
    internal SignedRatio ApplyVolatility(VolatilityInput input,Func<CurveRequest,ExactUnitPrice>? price)
    {
        ArgumentNullException.ThrowIfNull(input);
        if(input.Transport?.TimeBracket is {} bracket)
            return ApplyTimeBracketVolatility(input,input.Transport,bracket,price);
        SignedRatio value;
        Options.LatticeDecimal? scenarioFutures=null;
        if(VolatilityDynamics==Options.VolSurfaceDynamics.StickyMoneynessModel)
        {
            if(input.SourceKind==VolatilityInput.CurveTermStructureSource)
            {
                value=input.Ratio;
            }
            else if(input.Transport?.CoordinateKind==Options.SurfaceCoordinateKind.AtmForward)
            {
                _=Options.VolSurfaceTransport.RequireStickyMoneyness(input.Transport);
                value=input.Ratio;
            }
            else
            {
                var transport=Options.VolSurfaceTransport.RequireStickyMoneyness(input.Transport);
                if(price is null)
                    throw Error("instrument_context","Sticky-moneyness volatility evaluation requires the active scenario price resolver.");
                scenarioFutures=Options.LatticeDecimal.From(price(transport.Underlying!.Value).ToUnitPriceExact().Value);
                value=Options.VolSurfaceTransport.TransportVolatility(input,scenarioFutures.Value);
            }
        }
        else value=input.Ratio;
        if(!hasVolatilityShifts)return value;
        var chain=new List<ConnectedScenario>(Depth);
        for(var current=this;current is not null&&current.hasVolatilityShifts;current=current.Parent)
            if(!current.VolatilityShifts.IsEmpty)chain.Add(current);
        var basePositive=value.Numerator.Sign>0;
        var runningParams=input.Transport?.Parameters;
        var pendingCollinear=Options.LatticeDecimal.Parse("0");
        var zeroLd=Options.LatticeDecimal.Parse("0");
        for(var i=chain.Count-1;i>=0;i--)
        {
            VolatilityShift? matched=null;
            foreach(var shift in chain[i].VolatilityShifts)
            {
                var applies=shift.ParallelSurface
                    ?input.SurfaceId is {} sid&&shift.InputId==sid
                        &&(shift.Slice is null||input.Transport?.MatchesSlice(shift.Slice)==true)
                        &&(shift.BucketMonth is null||input.BucketMonth==shift.BucketMonth)
                    :shift.InputId==input.Id;
                if(!applies)continue;
                if(matched is not null)
                    throw Error("scenario_volatility","A layer cannot shift the same volatility input twice; use an explicit nested layer.");
                matched=shift;
            }
            if(matched is null)continue;
            if(matched.Convention==VolatilityShift.ModelParameterAdditive)
            {
                if(pendingCollinear!=zeroLd&&runningParams is not null&&input.Transport is {} transport)
                {
                    var model=Options.VolModels.Require(transport.ModelId);
                    if(model.Parameters.FirstOrDefault(p=>p.CollinearWithBasis==Options.VolSurfaceShockDefault.Absolute) is {} collinear)
                        runningParams=model.ShiftParameter(runningParams,collinear.Name,pendingCollinear);
                    pendingCollinear=zeroLd;
                }
                var delta=Options.VolSurfaceTransport.ModelParameterDelta(input.Transport,runningParams,matched.ModelParameter!,matched.Size,scenarioFutures,out runningParams);
                value+=delta;
            }
            else
            {
                var size=new SignedRatio(matched.Size.ScaledValue,ExactDecimal.WorkingScale);
                if(matched.Convention==VolatilityShift.ParentAdditive)
                {
                    value+=size;
                    if(matched.ParallelSurface&&runningParams is not null)
                        pendingCollinear+=Options.LatticeDecimal.From(matched.Size);
                }
                else if(matched.Convention==VolatilityShift.ParentMultiplicative)value*=new SignedRatio(1,1)+size;
                else throw Error("scenario_volatility","Unsupported volatility shift convention.");
            }
            if(value.Numerator.Sign<0)throw Error("scenario_volatility","A shifted volatility cannot be negative.");
            if(matched.ParallelSurface&&basePositive&&value.Numerator.Sign<=0)
                throw Error("scenario_volatility","A surface volatility shift must keep positive volatilities strictly positive.");
        }
        return value;
    }

    private SignedRatio ApplyTimeBracketVolatility(
        VolatilityInput input,
        Options.SurfaceSliceTransport transport,
        Options.SurfaceTimeBracketTransport bracket,
        Func<CurveRequest,ExactUnitPrice>? price)
    {
        var ep1Transport=transport.ForEndpoint(bracket.First);
        var ep2Transport=transport.ForEndpoint(bracket.Second);
        var s1=bracket.First.BaseVolatility;
        var s2=bracket.Second.BaseVolatility;
        var p1=bracket.First.Parameters;
        var p2=bracket.Second.Parameters;
        Options.LatticeDecimal? scenarioFutures=null;
        var endpointsChanged=false;

        if(VolatilityDynamics==Options.VolSurfaceDynamics.StickyMoneynessModel)
        {
            _=Options.VolSurfaceTransport.RequireStickyMoneyness(transport);
            if(price is null)
                throw Error("instrument_context","Sticky-moneyness volatility evaluation requires the active scenario price resolver.");
            scenarioFutures=Options.LatticeDecimal.From(price(transport.Underlying!.Value).ToUnitPriceExact().Value);
            if(scenarioFutures.Value!=transport.BaseFutures)
            {
                s1+=Options.VolSurfaceTransport.SmileSlide(ep1Transport,scenarioFutures.Value);
                s2+=Options.VolSurfaceTransport.SmileSlide(ep2Transport,scenarioFutures.Value);
                if(s1.CompareTo(Options.LatticeDecimal.Parse("0"))<=0||s2.CompareTo(Options.LatticeDecimal.Parse("0"))<=0)
                    throw Error("vol_dynamics_nonpositive","Sticky-moneyness smile transport produced a non-positive bracketing volatility at the shocked futures price.");
                endpointsChanged=true;
            }
        }

        var value=endpointsChanged?Options.VolSurfaceTransport.BlendTimeBracketRatio(bracket,s1,s2):input.Ratio;
        if(!hasVolatilityShifts)return value;

        var chain=new List<ConnectedScenario>(Depth);
        for(var current=this;current is not null&&current.hasVolatilityShifts;current=current.Parent)
            if(!current.VolatilityShifts.IsEmpty)chain.Add(current);

        var zero=Options.LatticeDecimal.Parse("0");
        var one=Options.LatticeDecimal.Parse("1");
        var basePositive=value.Numerator.Sign>0;
        var model=Options.VolModels.Require(transport.ModelId);
        var collinearParam=model.Parameters.FirstOrDefault(p=>p.CollinearWithBasis==Options.VolSurfaceShockDefault.Absolute);
        var pendingCollinear1=zero;
        var pendingCollinear2=zero;
        var hasDirectShift=false;

        for(var i=chain.Count-1;i>=0;i--)
        {
            VolatilityShift? directMatch=null;
            VolatilityShift? ep1Match=null;
            VolatilityShift? ep2Match=null;
            foreach(var shift in chain[i].VolatilityShifts)
            {
                if(!shift.ParallelSurface)
                {
                    if(shift.InputId!=input.Id)continue;
                    if(directMatch is not null||ep1Match is not null||ep2Match is not null)
                        throw Error("scenario_volatility","A layer cannot shift the same volatility input twice; use an explicit nested layer.");
                    directMatch=shift;
                    continue;
                }
                if(input.SurfaceId is not {} sid||shift.InputId!=sid)continue;
                if(shift.BucketMonth is not null&&input.BucketMonth!=shift.BucketMonth)continue;
                var hit1=shift.Slice is null||shift.Slice==bracket.First.Slice;
                var hit2=shift.Slice is null||shift.Slice==bracket.Second.Slice;
                if(!hit1&&!hit2)continue;
                if(directMatch is not null||(hit1&&ep1Match is not null)||(hit2&&ep2Match is not null))
                    throw Error("scenario_volatility","A layer cannot shift the same volatility input twice; use an explicit nested layer.");
                if(hit1)ep1Match=shift;
                if(hit2)ep2Match=shift;
            }
            if(directMatch is null&&ep1Match is null&&ep2Match is null)continue;

            if(directMatch is not null)
            {
                var size=new SignedRatio(directMatch.Size.ScaledValue,ExactDecimal.WorkingScale);
                if(directMatch.Convention==VolatilityShift.ParentAdditive)value+=size;
                else if(directMatch.Convention==VolatilityShift.ParentMultiplicative)value*=new SignedRatio(1,1)+size;
                else throw Error("scenario_volatility","Unsupported volatility shift convention.");
                if(value.Numerator.Sign<0)throw Error("scenario_volatility","A shifted volatility cannot be negative.");
                hasDirectShift=true;
                continue;
            }

            Options.LatticeDecimal ApplyEndpoint(Options.SurfaceSliceTransport epTransport,VolatilityShift shift,Options.LatticeDecimal sigma,ref Options.SmileParameters? epParams,ref Options.LatticeDecimal pendingCollinear)
            {
                if(shift.Convention==VolatilityShift.ModelParameterAdditive)
                {
                    if(pendingCollinear!=zero&&epParams is not null&&collinearParam is not null)
                    {
                        epParams=model.ShiftParameter(epParams,collinearParam.Name,pendingCollinear);
                        pendingCollinear=zero;
                    }
                    var deltaRatio=Options.VolSurfaceTransport.ModelParameterDelta(epTransport,epParams,shift.ModelParameter!,shift.Size,scenarioFutures,out var nextP);
                    epParams=nextP;
                    var delta=Options.LatticeDecimal.Parse(deltaRatio.Format(30,MidpointRounding.ToEven));
                    return sigma+delta;
                }
                var shiftLd=Options.LatticeDecimal.From(shift.Size);
                if(shift.Convention==VolatilityShift.ParentAdditive)
                {
                    if(epParams is not null&&collinearParam is not null)
                        pendingCollinear+=shiftLd;
                    return sigma+shiftLd;
                }
                if(shift.Convention==VolatilityShift.ParentMultiplicative)
                    return sigma*(one+shiftLd);
                throw Error("scenario_volatility","Unsupported volatility shift convention.");
            }

            var prevBlended=hasDirectShift?Options.VolSurfaceTransport.BlendTimeBracketRatio(bracket,s1,s2):SignedRatio.Zero;
            if(ep1Match is not null)s1=ApplyEndpoint(ep1Transport,ep1Match,s1,ref p1,ref pendingCollinear1);
            if(ep2Match is not null)s2=ApplyEndpoint(ep2Transport,ep2Match,s2,ref p2,ref pendingCollinear2);
            if(s1.CompareTo(zero)<=0||s2.CompareTo(zero)<=0)
                throw Error("scenario_volatility","A surface volatility shift must keep positive volatilities strictly positive.");
            var nextBlended=Options.VolSurfaceTransport.BlendTimeBracketRatio(bracket,s1,s2);
            if(!hasDirectShift)
            {
                value=nextBlended;
            }
            else if(ep1Match is not null&&ReferenceEquals(ep1Match,ep2Match)&&ep1Match.Convention==VolatilityShift.ParentMultiplicative)
            {
                var relSize=new SignedRatio(ep1Match.Size.ScaledValue,ExactDecimal.WorkingScale);
                value*=new SignedRatio(1,1)+relSize;
            }
            else
            {
                value+=nextBlended-prevBlended;
            }
            if(value.Numerator.Sign<0)throw Error("scenario_volatility","A shifted volatility cannot be negative.");
            if(basePositive&&value.Numerator.Sign<=0)
                throw Error("scenario_volatility","A surface volatility shift must keep positive volatilities strictly positive.");
        }
        return value;
    }
    public string? ClockPolicy=>Clock?.Policy??Parent?.ClockPolicy;
    public DateTimeOffset CalculationAt {get;}
    public GraphWork Work=>ReferenceEquals(session,Parent?.session)?default:session.Work;
    public ImmutableArray<ResolvedCurveShift> Shifts{get;}
    internal ImmutableArray<ImmutableArray<ResolvedCurveShift>> Layers{get;}
    internal TargetIndex Targets=>targets;

    private ConnectedScenario(ConnectedCurvePlan plan,GraphSession<ExactUnitPrice> session,TargetIndex targets,
        string id,ConnectedScenario? parent,ImmutableArray<ResolvedCurveShift> shifts,ImmutableArray<ImmutableArray<ResolvedCurveShift>> layers,ClockChange? clock=null,ImmutableArray<VolatilityShift> volatility=default,string? volatilityDynamics=null,ImmutableArray<ParallelRateShift> rates=default,ImmutableArray<FxShift> fxShifts=default)
    {RateShifts=rates.IsDefault?[]:rates;VolatilityShifts=volatility.IsDefault?[]:volatility;hasVolatilityShifts=!VolatilityShifts.IsEmpty||(parent?.hasVolatilityShifts??false);FxShifts=fxShifts.IsDefault?[]:fxShifts;hasFxShifts=!FxShifts.IsEmpty||(parent?.hasFxShifts??false);VolatilityDynamics=volatilityDynamics??parent?.VolatilityDynamics;Clock=clock;CalculationAt=clock?.At??parent?.CalculationAt??plan.Context.ValuationAt;Plan=plan;this.session=session;this.targets=targets;Id=id;Parent=parent;ParentId=parent?.Id;Shifts=shifts;Layers=layers;}

    public static ConnectedScenario Base(ConnectedCurvePlan plan,ConnectedCalculationCache? cache=null,CancellationToken cancellation=default,string? volatilityDynamics=null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellation.ThrowIfCancellationRequested();
        var dynamics=Options.VolSurfaceDynamics.ValidateOptional(volatilityDynamics);
        // Omit volatilityDynamics from the base digest when null or sticky_strike_v1 so pre-0473 scenario IDs stay byte-identical.
        var id=StreamingSha256Json.HashHex((plan,dynamics),static (w,s)=>
        {
            w.WriteStartObject();
            w.WriteString("version"u8,IdentityVersion);
            w.WriteString("plan"u8,s.plan.ManifestId);
            w.WritePropertyName("context"u8);
            StreamingSha256Json.WriteResolvedCalculationContext(w,s.plan.Context);
            w.WriteString("policy"u8,ConnectedCurves.NumericalPolicy);
            if(s.dynamics==Options.VolSurfaceDynamics.StickyMoneynessModel)
                w.WriteString("volatilityDynamics"u8,s.dynamics);
            w.WriteEndObject();
        });
        try{return new(plan,cache?.Bind(plan,cancellation)??plan.CreateSession(),plan.TargetIndex,id,null,[],[],volatilityDynamics:dynamics);}
        catch(CalculationException error){throw new MarketDataException(error.Code,error.Message);}
    }

    public ExactUnitPrice Price(CurvePointKey point,CancellationToken cancellation=default)
        =>Price(Plan.IndexOf(point),cancellation);

    internal ExactUnitPrice Price(int node,CancellationToken cancellation=default)
    {
        try{return session.Get(node,cancellation);}
        catch(CalculationException error){throw new MarketDataException(error.Code,error.Message);}
    }

    private bool IsDescendantOrSelf(ConnectedScenario ancestor)
    {
        if(ReferenceEquals(this,ancestor)||ReferenceEquals(Parent,ancestor))return true;
        for(var current=Parent;current is not null;current=current.Parent)
            if(ReferenceEquals(current,ancestor))return true;
        return false;
    }

    internal bool TryCollectAffectedNodesSince(ConnectedScenario ancestor,List<int> destination)
        =>ancestor is not null&&ReferenceEquals(Plan,ancestor.Plan)&&IsDescendantOrSelf(ancestor)&&
            session.TryCollectAffectedNodesSince(ancestor.session,destination);

    internal bool TryCollectVolatilityShiftsSince(ConnectedScenario ancestor,ref HashSet<Guid>? inputs,ref HashSet<Guid>? surfaces,
        ref HashSet<(Guid SurfaceId,Options.SurfaceSliceKey Slice)>? slices,ref HashSet<(Guid SurfaceId,DateOnly BucketMonth)>? buckets)
    {
        if(ancestor is null||!ReferenceEquals(Plan,ancestor.Plan)||!IsDescendantOrSelf(ancestor))return false;
        if(ReferenceEquals(this,ancestor)||!hasVolatilityShifts)return true;
        for(var current=this;current is not null&&!ReferenceEquals(current,ancestor);current=current.Parent)
            foreach(var shift in current.VolatilityShifts)
            {
                if(shift.ParallelSurface)
                {
                    (surfaces??=[]).Add(shift.InputId);
                    if(shift.Slice is {} slice)(slices??=[]).Add((shift.InputId,slice));
                    if(shift.BucketMonth is {} month)(buckets??=[]).Add((shift.InputId,month));
                }
                else (inputs??=[]).Add(shift.InputId);
            }
        return true;
    }

    public ImmutableArray<ConnectedCurvePoint> ResolveTarget(CurveShockCoordinate coordinate,CurveShockTarget target,CancellationToken cancellation=default)
        =>ResolveTarget(targets,coordinate,target,cancellation);
    private static ImmutableArray<ConnectedCurvePoint> ResolveTarget(TargetIndex targets,CurveShockCoordinate coordinate,CurveShockTarget target,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!Enum.IsDefined(coordinate))throw Error("scenario_coordinate","Select a supported price-input or computed-output coordinate.");
        if(target is null)throw Error("scenario_target","Supply an explicit curve target.");
        var selected=targets.Resolve(target,cancellation);
        foreach(var point in selected)
        {
            cancellation.ThrowIfCancellationRequested();var source=point.Expression as ConnectedSource;
            if(coordinate==CurveShockCoordinate.MarketQuote&&(source is null||source.Input.Use!=InputUse.Variable))
                throw Error("scenario_coordinate","An input shock requires a live primitive quote; frozen facts and computed outputs are different coordinates.");
            if(coordinate==CurveShockCoordinate.ComputedOutput&&source is not null)
                throw Error("scenario_coordinate","An output shock requires a computed curve point; select the input coordinate for primitive quotes.");
        }
        return selected;
    }

    public void ValidateShifts(ImmutableArray<CurveShift> shifts,CancellationToken cancellation=default)
        =>_=ResolveShifts(shifts,point=>Price(point,cancellation),cancellation);

    public ConnectedScenario WithShifts(ImmutableArray<CurveShift> shifts,CancellationToken cancellation=default)
        =>WithLayer(shifts,null,[],[],[],cancellation);
    public ConnectedScenario WithClock(ClockChange clock,CancellationToken cancellation=default)
        =>WithLayer([],clock,[],[],[],cancellation);
    public ConnectedScenario WithFxShifts(ImmutableArray<FxShift> fxShifts,CancellationToken cancellation=default)
        =>WithLayer([],null,[],[],fxShifts,cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,CancellationToken cancellation=default)
        =>WithLayer(shifts,clock,volatility,[],[],cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,ImmutableArray<ParallelRateShift> rates,CancellationToken cancellation=default)
        =>WithLayer(shifts,clock,volatility,rates,[],cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,ImmutableArray<FxShift> fxShifts,CancellationToken cancellation=default)
        =>WithLayer(shifts,clock,volatility,[],fxShifts,cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,ImmutableArray<ParallelRateShift> rates,ImmutableArray<FxShift> fxShifts,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(Depth>=GraphSession<ExactUnitPrice>.MaximumDepth)throw Error("scenario_depth","The scenario layer depth exceeds the supported bound.");
        var normalizedFx=fxShifts.IsDefault?ImmutableArray<FxShift>.Empty:fxShifts;
        if(shifts.IsDefault||volatility.IsDefault||rates.IsDefault||shifts.IsEmpty&&clock is null&&volatility.IsEmpty&&rates.IsEmpty&&normalizedFx.IsEmpty)
            throw Error("scenario_shift","Supply an explicit nonempty typed scenario layer.");
        clock?.Require(Plan.Context.ValuationAt,CalculationAt);
        ParallelRateShift.Require(rates);
        rates=[..rates.OrderBy(r=>r.Curve.Revision.CatalogId).ThenBy(r=>r.Curve.Revision.RevisionId).ThenBy(r=>r.Curve.Code,StringComparer.Ordinal)];
        if(volatility.Any(v=>v is null||v.InputId==Guid.Empty||v.Size==default||
            v.Convention is not(VolatilityShift.ParentAdditive or VolatilityShift.ParentMultiplicative or VolatilityShift.ModelParameterAdditive)||
            v.Convention==VolatilityShift.ParentMultiplicative&&v.Size.CompareTo(NegativeOne)<=0||
            v.Slice is not null&&(!v.ParallelSurface||v.Slice.ExpiryAt==default||string.IsNullOrWhiteSpace(v.Slice.UnderlyingCode)||v.Slice.UnderlyingCode.Trim()!=v.Slice.UnderlyingCode)||
            v.BucketMonth is {} bm&&(!v.ParallelSurface||v.Slice is not null||v.ModelParameter is not null||bm==default||bm.Day!=1||bm<new DateOnly(1901,1,1)||bm>=new DateOnly(2200,1,1))||
            (v.Convention==VolatilityShift.ModelParameterAdditive?string.IsNullOrWhiteSpace(v.ModelParameter):v.ModelParameter is not null)||
            v.ModelParameter is not null&&!v.ParallelSurface)||
            volatility.Select(v=>(v.ParallelSurface,v.InputId,v.Slice,v.BucketMonth,v.ModelParameter)).Distinct().Count()!=volatility.Length)
            throw Error("scenario_volatility","Supply distinct exact volatility inputs, surfaces, slices, bucket months or model parameters with explicit nonzero shifts.");
        if(!normalizedFx.IsEmpty)
        {
            var fxByPair=new Dictionary<(ReferenceKey First,ReferenceKey Second),List<FxShift>>();
            foreach(var fx in normalizedFx)
            {
                if(fx is null||fx.Size==default||
                    fx.Convention is not(FxShift.ParentAdditive or FxShift.ParentMultiplicative)||
                    fx.Convention==FxShift.ParentMultiplicative&&fx.Size.CompareTo(NegativeOne)<=0||
                    fx.BaseCurrency.Revision!=fx.QuoteCurrency.Revision||
                    string.Equals(fx.BaseCurrency.Code,fx.QuoteCurrency.Code,StringComparison.OrdinalIgnoreCase)||
                    fx.SourceCode is not null&&(string.IsNullOrWhiteSpace(fx.SourceCode)||fx.SourceCode.Trim()!=fx.SourceCode))
                    throw Error("scenario_fx","Supply distinct exact FX currency pairs with explicit nonzero shifts and supported conventions.");
                Money.RequireKey(fx.BaseCurrency);Money.RequireKey(fx.QuoteCurrency);
                var canonicalPair=string.CompareOrdinal(fx.BaseCurrency.Code,fx.QuoteCurrency.Code)<0
                    ?(fx.BaseCurrency,fx.QuoteCurrency):(fx.QuoteCurrency,fx.BaseCurrency);
                if(!fxByPair.TryGetValue(canonicalPair,out var existing))fxByPair.Add(canonicalPair,existing=[]);
                if(existing.Any(other=>
                    (other.ValueDate is null||fx.ValueDate is null||other.ValueDate==fx.ValueDate)&&
                    (other.SourceCode is null||fx.SourceCode is null||string.Equals(other.SourceCode,fx.SourceCode,StringComparison.Ordinal))))
                    throw Error("scenario_fx","A layer cannot contain overlapping FX shifts for the same currency pair (directly or inversely); use an explicit nested layer.");
                existing.Add(fx);
            }
        }
        var ordered=shifts.IsEmpty?[]:ResolveShifts(shifts,point=>Price(point,cancellation),cancellation);
        var vol=volatility.Length<=1?volatility:volatility.OrderBy(v=>v.ParallelSurface).ThenBy(v=>v.InputId)
            .ThenBy(v=>v.Slice?.ExpiryAt).ThenBy(v=>v.Slice?.UnderlyingCode,StringComparer.Ordinal)
            .ThenBy(v=>v.BucketMonth)
            .ThenBy(v=>v.ModelParameter,StringComparer.Ordinal).ToImmutableArray();
        var orderedFx=normalizedFx.OrderBy(f=>f.BaseCurrency.Code,StringComparer.Ordinal)
            .ThenBy(f=>f.QuoteCurrency.Code,StringComparer.Ordinal)
            .ThenBy(f=>f.ValueDate)
            .ThenBy(f=>f.SourceCode,StringComparer.Ordinal).ToImmutableArray();
        // A price graph is one projection of this ancestry. Clock and volatility
        // edits share it unchanged; pricers consume all edits from this one child.
        // Emit parallelSurface/slice/bucketMonth/modelParameter/fx only when present so earlier scenario hashes stay byte-identical.
        string id;
        if(orderedFx.IsEmpty)
        {
            id=StreamingSha256Json.HashHex((ParentId:Id,Clock:clock,Vol:vol,Ordered:ordered),static (w,state)=>
        {
            w.WriteStartObject();
            w.WriteString("version"u8,IdentityVersion);
            w.WriteString("parent"u8,state.ParentId);
            w.WritePropertyName("clock"u8);
            if(state.Clock is {} c)StreamingSha256Json.WriteClockChange(w,c);
            else w.WriteNullValue();
            w.WritePropertyName("volatility"u8);
            w.WriteStartArray();
            foreach(var v in state.Vol)StreamingSha256Json.WriteVolatilityShiftDigest(w,v);
            w.WriteEndArray();
            w.WritePropertyName("prices"u8);
            w.WriteStartArray();
            foreach(var s in state.Ordered)
            {
                w.WriteStartObject();
                w.WriteNumber("Coordinate"u8,(int)s.Coordinate);
                w.WritePropertyName("Point"u8);
                StreamingSha256Json.WriteCurvePointKey(w,s.Point);
                w.WriteString("size"u8,s.Size.ToString());
                w.WritePropertyName("currency"u8);
                StreamingSha256Json.WriteReferenceKey(w,s.Unit.Currency);
                w.WritePropertyName("quantity"u8);
                StreamingSha256Json.WriteReferenceKey(w,s.Unit.Quantity);
                w.WriteString("multiplier"u8,s.Unit.Multiplier.ToString());
                w.WritePropertyName("Input"u8);
                if(s.Input is {} inp)StreamingSha256Json.WriteInputKey(w,inp);
                else w.WriteNullValue();
                w.WritePropertyName("Observation"u8);
                if(s.Observation is {} obs)StreamingSha256Json.WriteObservationKey(w,obs);
                else w.WriteNullValue();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
        // Earlier scenarios retain their exact identities when no rate layer is selected.
        if(!rates.IsEmpty)id=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {version="valuation_input_scenario_rates_v1",layer=id,rates=rates.Select(r=>new{r.Curve,size=r.Size.ToString(),r.Policy})})));
        }
        else
        {
            object DigestVol(VolatilityShift v)
            {
                if(v.BucketMonth is {} bm)
                    return new{v.InputId,size=v.Size.ToString(),v.Convention,v.ParallelSurface,bucketMonth=bm.ToString("yyyy-MM",System.Globalization.CultureInfo.InvariantCulture)};
                if(v.Slice is null&&v.ModelParameter is null)
                    return v.ParallelSurface
                        ?new{v.InputId,size=v.Size.ToString(),v.Convention,v.ParallelSurface}
                        :new{v.InputId,size=v.Size.ToString(),v.Convention};
                var normSlice=v.Slice is null?null:new Options.SurfaceSliceKey(v.Slice.ExpiryAt.ToUniversalTime(),v.Slice.UnderlyingCode);
                if(normSlice is not null&&v.ModelParameter is not null)
                    return new{v.InputId,size=v.Size.ToString(),v.Convention,v.ParallelSurface,slice=normSlice,modelParameter=v.ModelParameter};
                if(normSlice is not null)
                    return new{v.InputId,size=v.Size.ToString(),v.Convention,v.ParallelSurface,slice=normSlice};
                return new{v.InputId,size=v.Size.ToString(),v.Convention,v.ParallelSurface,modelParameter=v.ModelParameter};
            }
            var pricesPayload=ordered.Select(s=>new{s.Coordinate,s.Point,size=s.Size.ToString(),currency=s.Unit.Currency,quantity=s.Unit.Quantity,multiplier=s.Unit.Multiplier.ToString(),s.Input,s.Observation});
            var fxDigest=orderedFx.Select(f=>new{baseCurrency=f.BaseCurrency,quoteCurrency=f.QuoteCurrency,size=f.Size.ToString(),f.Convention,
                valueDate=f.ValueDate?.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),f.SourceCode});
            id=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {version=IdentityVersion,parent=Id,clock,volatility=vol.Select(DigestVol),fx=fxDigest,prices=pricesPayload})));
            if(!rates.IsEmpty)id=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {version="valuation_input_scenario_rates_v1",layer=id,rates=rates.Select(r=>new{r.Curve,size=r.Size.ToString(),r.Policy})})));
        }
        GraphSession<ExactUnitPrice> child;
        if(orderedFx.IsEmpty)
        {
            child=session;
        if(!ordered.IsEmpty)
        {
            try
            {
                if(ordered.Length==1)
                {
                    var s=ordered[0];
                    child=session.WithOffset(s.Node,ExactUnitPrice.FromExactDecimal(s.Size,s.Unit),cancellation);
                }
                else
                {
                    var map=new Dictionary<int,ExactUnitPrice>(ordered.Length);
                    foreach(var s in ordered)map.Add(s.Node,ExactUnitPrice.FromExactDecimal(s.Size,s.Unit));
                    child=session.WithOffsets(map,cancellation);
                }
            }
            catch(CalculationException error){throw new MarketDataException(error.Code,error.Message);}
        }
        }
        else
        {
            var affectedFxNodes=Plan.FxNodes.IsEmpty?[]:Plan.AffectedFxNodes(orderedFx);
            child=session;
        if(!ordered.IsEmpty||affectedFxNodes.Count>0)
        {
            var offsets=ordered.IsEmpty?null:ordered.ToDictionary(s=>s.Node,s=>ExactUnitPrice.FromPrice(new(s.Size,s.Unit)));
            GraphEvaluator<ExactUnitPrice>? nextEvaluator=null;
            if(affectedFxNodes.Count>0)
            {
                // Build full FX ancestry chain (child -> ... -> root) once for deterministic node evaluation.
                var chain=new List<ConnectedScenario>(Depth+1);
                var placeholder=new ConnectedScenario(Plan,session,targets,id,this,ordered,Layers.Add(ordered),clock,vol,VolatilityDynamics,rates,orderedFx);
                for(var cur=placeholder;cur is not null&&cur.hasFxShifts;cur=cur.Parent)
                    if(!cur.FxShifts.IsEmpty)chain.Add(cur);
                nextEvaluator=Plan.CreateEvaluator(leg=>ApplyFxChain(chain,leg.BaseCurrency,leg.QuoteCurrency,leg.BaseRate,leg.ValueDate,leg.SourceCode));
            }
            try{child=session.WithOverlay(offsets,affectedFxNodes.Count>0?affectedFxNodes:null,nextEvaluator,cancellation);}
            catch(CalculationException error){throw new MarketDataException(error.Code,error.Message);}
        }
        }
        return new(Plan,child,targets,id,this,ordered,Layers.Add(ordered),clock,vol,VolatilityDynamics,rates,orderedFx);
    }

    internal ImmutableArray<ResolvedCurveShift> ResolveShifts(ImmutableArray<CurveShift> shifts,Func<CurvePointKey,ExactUnitPrice> price,CancellationToken cancellation)
        =>ResolveShifts(Plan,targets,shifts,price,cancellation);
    internal static ImmutableArray<ResolvedCurveShift> ResolveShifts(ConnectedCurvePlan plan,TargetIndex targets,
        ImmutableArray<CurveShift> shifts,Func<CurvePointKey,ExactUnitPrice> price,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(shifts.IsDefaultOrEmpty)
            throw Error("scenario_shift","Supply nonzero signed absolute shifts with explicit targets, units and the parent-additive convention.");
        foreach(var s in shifts)
            if(s is null||s.Target is null||s.Unit is null||s.Size==default||s.Convention!=CurveShift.ParentAdditive)
                throw Error("scenario_shift","Supply nonzero signed absolute shifts with explicit targets, units and the parent-additive convention.");
        ImmutableArray<ConnectedCurvePoint>? firstSelected=null;
        if(shifts.Length==1)
        {
            var single=shifts[0];
            var selected=ResolveTarget(targets,single.Coordinate,single.Target,cancellation);
            if(selected.Length==1)
            {
                cancellation.ThrowIfCancellationRequested();
                var point=selected[0];
                var node=plan.IndexOf(point.Key);
                if(point.Unit!=single.Unit)throw Error("unit_mismatch","A shift must retain its target's exact price unit and quote multiplier.");
                var source=point.Expression as ConnectedSource;
                if(single.Coordinate==CurveShockCoordinate.MarketQuote)
                {
                    var moved=price(point.Key).Add(ExactUnitPrice.FromExactDecimal(single.Size,single.Unit)).ToExactDecimal();
                    if(moved.CompareTo(source!.Quote.Minimum)<0||moved.CompareTo(source!.Quote.Maximum)>0)
                        throw Error("price_domain","The shifted quote is outside its explicitly selected domain.");
                }
                return [new(single.Coordinate,point.Key,node,single.Unit,single.Size,source?.Input,source?.Observation.Key)];
            }
            firstSelected=selected;
        }
        var resolved=new Dictionary<int,ResolvedCurveShift>();
        for(var i=0;i<shifts.Length;i++)
        {
            var shift=shifts[i];
            var selected=i==0&&firstSelected is {} cached?cached:ResolveTarget(targets,shift.Coordinate,shift.Target,cancellation);var aliases=new HashSet<int>();
            foreach(var point in selected)
            {
                cancellation.ThrowIfCancellationRequested();var node=plan.IndexOf(point.Key);
                if(!aliases.Add(node))continue; // Exact aliases of one input receive one shared shift.
                if(resolved.ContainsKey(node))throw Error("scenario_target","A layer cannot shift the same resolved coordinate twice; use an explicit nested layer.");
                if(point.Unit!=shift.Unit)throw Error("unit_mismatch","A shift must retain its target's exact price unit and quote multiplier.");
                var source=point.Expression as ConnectedSource;
                if(shift.Coordinate==CurveShockCoordinate.MarketQuote)
                {
                    var moved=price(point.Key).Add(ExactUnitPrice.FromExactDecimal(shift.Size,shift.Unit)).ToExactDecimal();
                    if(moved.CompareTo(source!.Quote.Minimum)<0||moved.CompareTo(source!.Quote.Maximum)>0)
                        throw Error("price_domain","The shifted quote is outside its explicitly selected domain.");
                }
                resolved.Add(node,new(shift.Coordinate,point.Key,node,shift.Unit,shift.Size,source?.Input,source?.Observation.Key));
            }
        }
        var result=new ResolvedCurveShift[resolved.Count];
        var idx=0;
        foreach(var item in resolved.Values)result[idx++]=item;
        if(result.Length>1)Array.Sort(result,static (a,b)=>a.Node.CompareTo(b.Node));
        return System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(result);
    }

    internal sealed class TargetIndex
    {
        private sealed class CurvePoints
        {
            public ConnectedCurvePoint[] Ordered{get;}
            public int[] MaximumEnd{get;}
            public Dictionary<ContractKey,ConnectedCurvePoint[]> Contracts{get;}
            public CurvePoints(ReadOnlySpan<ConnectedCurvePoint> slice)
            {
                Ordered=slice.ToArray();
                if(Ordered.Length>1)Array.Sort(Ordered,static (a,b)=>
                {
                    var c=a.DeliveryFrom.CompareTo(b.DeliveryFrom);
                    if(c!=0)return c;
                    c=a.DeliveryTo.CompareTo(b.DeliveryTo);
                    return c!=0?c:a.Key.PointId.CompareTo(b.Key.PointId);
                });
                MaximumEnd=new int[Ordered.Length];var end=0;
                Dictionary<ContractKey,List<ConnectedCurvePoint>>? multi=null;
                Contracts=new Dictionary<ContractKey,ConnectedCurvePoint[]>(Ordered.Length);
                for(var i=0;i<Ordered.Length;i++)
                {
                    var pt=Ordered[i];
                    end=Math.Max(end,pt.DeliveryTo.DayNumber);MaximumEnd[i]=end;
                    if(pt.Contract is not {} contract)continue;
                    if(multi is not null&&multi.TryGetValue(contract.Key,out var list)){list.Add(pt);continue;}
                    if(Contracts.TryGetValue(contract.Key,out var first))
                    {
                        multi??=[];
                        multi.Add(contract.Key,[first[0],pt]);
                    }
                    else Contracts.Add(contract.Key,[pt]);
                }
                if(multi is not null)
                    foreach(var (k,list) in multi)Contracts[k]=list.ToArray();
            }
        }
        private readonly ConnectedCurvePlan plan;
        private readonly Dictionary<CurveKey,CurvePoints> curves;
        public TargetIndex(ConnectedCurvePlan plan)
        {
            this.plan=plan;
            curves=new Dictionary<CurveKey,CurvePoints>();
            var ordered=plan.OrderedPoints.AsSpan();
            var start=0;
            while(start<ordered.Length)
            {
                var curveKey=ordered[start].Key.Curve;
                var end=start+1;
                while(end<ordered.Length&&ordered[end].Key.Curve==curveKey)end++;
                curves.Add(curveKey,new CurvePoints(ordered[start..end]));
                start=end;
            }
        }
        public ImmutableArray<ConnectedCurvePoint> Resolve(CurveShockTarget target,CancellationToken cancellation)
        {
            if(!curves.TryGetValue(target.Curve,out var curve))throw Error("scenario_target","The exact target curve is outside this resolved calculation plan.");
            IEnumerable<ConnectedCurvePoint> selected;
            switch(target)
            {
                case ParallelCurveTarget: selected=curve.Ordered;break;
                case ContractCurveTarget contract:
                    if(!curve.Contracts.TryGetValue(contract.Contract,out var matches))throw Error("scenario_target","The exact dated contract is absent from the selected curve.");
                    selected=matches;break;
                case PointCurveTarget points:
                    if(points.Points.IsDefaultOrEmpty||points.Points.Any(p=>p==Guid.Empty)||points.Points.Distinct().Count()!=points.Points.Length)
                        throw Error("scenario_target","Select distinct retained point identities for a curve bucket.");
                    selected=points.Points.Order().Select(id=>plan.Points.TryGetValue(new(target.Curve,id),out var point)?point:
                        throw Error("scenario_target","A selected point is absent from this exact curve version."));break;
                case DeliveryBucketCurveTarget bucket:
                    if(bucket.From>=bucket.To||bucket.Convention!=DeliveryBucketCurveTarget.WholeDelivery)
                        throw Error("scenario_bucket","Select a nonempty half-open delivery bucket and its whole-point containment convention.");
                    var start=0;var end=curve.Ordered.Length;
                    while(start<end){var middle=start+(end-start)/2;if(curve.MaximumEnd[middle]<=bucket.From.DayNumber)start=middle+1;else end=middle;}
                    var contained=new List<ConnectedCurvePoint>();
                    for(var i=start;i<curve.Ordered.Length&&curve.Ordered[i].DeliveryFrom<bucket.To;i++)
                    {
                        cancellation.ThrowIfCancellationRequested();var point=curve.Ordered[i];
                        if(point.PointDate is not null||point.DeliveryTo<=bucket.From)continue;
                        if(point.DeliveryFrom<bucket.From||point.DeliveryTo>bucket.To)
                            throw Error("scenario_bucket","A bucket boundary splits a retained curve point; select explicit points or a supported full delivery range.");
                        contained.Add(point);
                    }
                    selected=contained;break;
                default:throw Error("scenario_target","Unsupported curve target selection.");
            }
            var result=selected.ToImmutableArray();
            if(result.IsEmpty)throw Error("scenario_target","The selected curve bucket contains no retained points.");
            return result;
        }
    }
    private static MarketDataException Error(string code,string message)=>new(code,message);
}
