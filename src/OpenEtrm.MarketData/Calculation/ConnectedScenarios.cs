using OpenEtrm.Shared.Calculation;
using OpenEtrm.Shared.Numerics;
using OpenEtrm.MarketData.Trading;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    public ImmutableArray<FxShift> FxShifts{get;}
    public string? VolatilityDynamics{get;}
    internal bool HasVolatilityShifts=>hasVolatilityShifts;
    internal bool HasFxShifts=>hasFxShifts;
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
        for(var i=chain.Count-1;i>=0;i--)
        {
            VolatilityShift? matched=null;
            foreach(var shift in chain[i].VolatilityShifts)
            {
                var applies=shift.ParallelSurface
                    ?input.SurfaceId is {} sid&&shift.InputId==sid
                        &&(shift.Slice is null||input.Transport?.Slice==shift.Slice)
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
                var delta=Options.VolSurfaceTransport.ModelParameterDelta(input.Transport,runningParams,matched.ModelParameter!,matched.Size,scenarioFutures,out runningParams);
                value+=delta;
            }
            else
            {
                var size=new SignedRatio(matched.Size.ScaledValue,ExactDecimal.WorkingScale);
                if(matched.Convention==VolatilityShift.ParentAdditive)
                {
                    value+=size;
                    if(matched.ParallelSurface&&runningParams is not null&&input.Transport is {} transport)
                    {
                        var model=Options.VolModels.Require(transport.ModelId);
                        if(model.Parameters.Any(p=>p.CollinearWithBasis==Options.VolSurfaceShockDefault.Absolute))
                            runningParams=new Options.SmileParameters(runningParams.A+Options.LatticeDecimal.From(matched.Size),runningParams.B,runningParams.C);
                    }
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
    public string? ClockPolicy=>Clock?.Policy??Parent?.ClockPolicy;
    public DateTimeOffset CalculationAt {get;}
    public GraphWork Work=>ReferenceEquals(session,Parent?.session)?default:session.Work;
    public ImmutableArray<ResolvedCurveShift> Shifts{get;}
    internal ImmutableArray<ImmutableArray<ResolvedCurveShift>> Layers{get;}
    internal TargetIndex Targets=>targets;

    private ConnectedScenario(ConnectedCurvePlan plan,GraphSession<ExactUnitPrice> session,TargetIndex targets,
        string id,ConnectedScenario? parent,ImmutableArray<ResolvedCurveShift> shifts,ImmutableArray<ImmutableArray<ResolvedCurveShift>> layers,ClockChange? clock=null,ImmutableArray<VolatilityShift> volatility=default,string? volatilityDynamics=null,ImmutableArray<FxShift> fxShifts=default)
    {VolatilityShifts=volatility.IsDefault?[]:volatility;hasVolatilityShifts=!VolatilityShifts.IsEmpty||(parent?.hasVolatilityShifts??false);FxShifts=fxShifts.IsDefault?[]:fxShifts;hasFxShifts=!FxShifts.IsEmpty||(parent?.hasFxShifts??false);VolatilityDynamics=volatilityDynamics??parent?.VolatilityDynamics;Clock=clock;CalculationAt=clock?.At??parent?.CalculationAt??plan.Context.ValuationAt;Plan=plan;this.session=session;this.targets=targets;Id=id;Parent=parent;ParentId=parent?.Id;Shifts=shifts;Layers=layers;}

    public static ConnectedScenario Base(ConnectedCurvePlan plan,ConnectedCalculationCache? cache=null,CancellationToken cancellation=default,string? volatilityDynamics=null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellation.ThrowIfCancellationRequested();
        var dynamics=Options.VolSurfaceDynamics.ValidateOptional(volatilityDynamics);
        // Omit volatilityDynamics from the base digest when null or sticky_strike_v1 so pre-0473 scenario IDs stay byte-identical.
        var id=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            dynamics==Options.VolSurfaceDynamics.StickyMoneynessModel
                ?(object)new{version=IdentityVersion,plan=plan.ManifestId,context=plan.Context,policy=ConnectedCurves.NumericalPolicy,volatilityDynamics=dynamics}
                :new{version=IdentityVersion,plan=plan.ManifestId,context=plan.Context,policy=ConnectedCurves.NumericalPolicy})));
        try{return new(plan,cache?.Bind(plan,cancellation)??plan.CreateSession(),new(plan),id,null,[],[],volatilityDynamics:dynamics);}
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
        =>WithLayer(shifts,null,[],default,cancellation);
    public ConnectedScenario WithClock(ClockChange clock,CancellationToken cancellation=default)
        =>WithLayer([],clock,[],default,cancellation);
    public ConnectedScenario WithFxShifts(ImmutableArray<FxShift> fxShifts,CancellationToken cancellation=default)
        =>WithLayer([],null,[],fxShifts,cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,CancellationToken cancellation=default)
        =>WithLayer(shifts,clock,volatility,default,cancellation);
    public ConnectedScenario WithLayer(ImmutableArray<CurveShift> shifts,ClockChange? clock,ImmutableArray<VolatilityShift> volatility,ImmutableArray<FxShift> fxShifts,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(Depth>=GraphSession<ExactUnitPrice>.MaximumDepth)throw Error("scenario_depth","The scenario layer depth exceeds the supported bound.");
        var normalizedFx=fxShifts.IsDefault?ImmutableArray<FxShift>.Empty:fxShifts;
        if(shifts.IsDefault||volatility.IsDefault||shifts.IsEmpty&&clock is null&&volatility.IsEmpty&&normalizedFx.IsEmpty)
            throw Error("scenario_shift","Supply an explicit nonempty typed scenario layer.");
        clock?.Require(Plan.Context.ValuationAt,CalculationAt);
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
        var vol=volatility.OrderBy(v=>v.ParallelSurface).ThenBy(v=>v.InputId)
            .ThenBy(v=>v.Slice?.ExpiryAt).ThenBy(v=>v.Slice?.UnderlyingCode,StringComparer.Ordinal)
            .ThenBy(v=>v.BucketMonth)
            .ThenBy(v=>v.ModelParameter,StringComparer.Ordinal).ToImmutableArray();
        var orderedFx=normalizedFx.OrderBy(f=>f.BaseCurrency.Code,StringComparer.Ordinal)
            .ThenBy(f=>f.QuoteCurrency.Code,StringComparer.Ordinal)
            .ThenBy(f=>f.ValueDate)
            .ThenBy(f=>f.SourceCode,StringComparer.Ordinal).ToImmutableArray();
        // A price graph is one projection of this ancestry. Clock and volatility
        // edits share it unchanged; pricers consume all edits from this one child.
        // Emit parallelSurface/slice/bucketMonth/modelParameter only when present so pre-0470, pre-0479 and pre-0489 scenario hashes stay byte-identical.
        // Emit fx only when present so pre-FX scenario hashes stay byte-identical.
        static object DigestVol(VolatilityShift v)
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
        var digestPayload=orderedFx.IsEmpty
            ?(object)new{version=IdentityVersion,parent=Id,clock,volatility=vol.Select(DigestVol),prices=pricesPayload}
            :new{version=IdentityVersion,parent=Id,clock,volatility=vol.Select(DigestVol),
                fx=orderedFx.Select(f=>new{baseCurrency=f.BaseCurrency,quoteCurrency=f.QuoteCurrency,size=f.Size.ToString(),f.Convention,
                    valueDate=f.ValueDate?.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),f.SourceCode}),
                prices=pricesPayload};
        var id=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(digestPayload)));
        var affectedFxNodes=orderedFx.IsEmpty||Plan.FxNodes.IsEmpty?[]:Plan.AffectedFxNodes(orderedFx);
        var child=session;
        if(!ordered.IsEmpty||affectedFxNodes.Count>0)
        {
            var offsets=ordered.IsEmpty?null:ordered.ToDictionary(s=>s.Node,s=>ExactUnitPrice.FromPrice(new(s.Size,s.Unit)));
            GraphEvaluator<ExactUnitPrice>? nextEvaluator=null;
            if(affectedFxNodes.Count>0)
            {
                // Build full FX ancestry chain (child -> ... -> root) once for deterministic node evaluation.
                var chain=new List<ConnectedScenario>(Depth+1);
                var placeholder=new ConnectedScenario(Plan,session,targets,id,this,ordered,Layers.Add(ordered),clock,vol,VolatilityDynamics,orderedFx);
                for(var cur=placeholder;cur is not null&&cur.hasFxShifts;cur=cur.Parent)
                    if(!cur.FxShifts.IsEmpty)chain.Add(cur);
                nextEvaluator=Plan.CreateEvaluator(leg=>ApplyFxChain(chain,leg.BaseCurrency,leg.QuoteCurrency,leg.BaseRate,leg.ValueDate,leg.SourceCode));
            }
            try{child=session.WithOverlay(offsets,affectedFxNodes.Count>0?affectedFxNodes:null,nextEvaluator,cancellation);}
            catch(CalculationException error){throw new MarketDataException(error.Code,error.Message);}
        }
        return new(Plan,child,targets,id,this,ordered,Layers.Add(ordered),clock,vol,VolatilityDynamics,orderedFx);
    }

    internal ImmutableArray<ResolvedCurveShift> ResolveShifts(ImmutableArray<CurveShift> shifts,Func<CurvePointKey,ExactUnitPrice> price,CancellationToken cancellation)
        =>ResolveShifts(Plan,targets,shifts,price,cancellation);
    internal static ImmutableArray<ResolvedCurveShift> ResolveShifts(ConnectedCurvePlan plan,TargetIndex targets,
        ImmutableArray<CurveShift> shifts,Func<CurvePointKey,ExactUnitPrice> price,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(shifts.IsDefaultOrEmpty||shifts.Any(s=>s is null||s.Target is null||s.Unit is null||s.Size==default||s.Convention!=CurveShift.ParentAdditive))
            throw Error("scenario_shift","Supply nonzero signed absolute shifts with explicit targets, units and the parent-additive convention.");
        var resolved=new Dictionary<int,ResolvedCurveShift>();
        foreach(var shift in shifts)
        {
            var selected=ResolveTarget(targets,shift.Coordinate,shift.Target,cancellation);var aliases=new HashSet<int>();
            foreach(var point in selected)
            {
                cancellation.ThrowIfCancellationRequested();var node=plan.IndexOf(point.Key);
                if(!aliases.Add(node))continue; // Exact aliases of one input receive one shared shift.
                if(resolved.ContainsKey(node))throw Error("scenario_target","A layer cannot shift the same resolved coordinate twice; use an explicit nested layer.");
                if(point.Unit!=shift.Unit)throw Error("unit_mismatch","A shift must retain its target's exact price unit and quote multiplier.");
                var source=point.Expression as ConnectedSource;
                if(shift.Coordinate==CurveShockCoordinate.MarketQuote)
                {
                    var moved=price(point.Key).Add(ExactUnitPrice.FromPrice(new(shift.Size,shift.Unit))).ToUnitPriceExact();
                    if(moved.Value.CompareTo(source!.Quote.Minimum)<0||moved.Value.CompareTo(source!.Quote.Maximum)>0)
                        throw Error("price_domain","The shifted quote is outside its explicitly selected domain.");
                }
                resolved.Add(node,new(shift.Coordinate,point.Key,node,shift.Unit,shift.Size,source?.Input,source?.Observation.Key));
            }
        }
        return resolved.Values.OrderBy(s=>s.Node).ToImmutableArray();
    }

    internal sealed class TargetIndex
    {
        private sealed class CurvePoints
        {
            public ConnectedCurvePoint[] Ordered{get;}
            public int[] MaximumEnd{get;}
            public Dictionary<ContractKey,ConnectedCurvePoint[]> Contracts{get;}
            public CurvePoints(IEnumerable<ConnectedCurvePoint> points)
            {
                Ordered=points.OrderBy(p=>p.DeliveryFrom).ThenBy(p=>p.DeliveryTo).ThenBy(p=>p.Key.PointId).ToArray();
                MaximumEnd=new int[Ordered.Length];var end=0;
                for(var i=0;i<Ordered.Length;i++){end=Math.Max(end,Ordered[i].DeliveryTo.DayNumber);MaximumEnd[i]=end;}
                Contracts=Ordered.Where(p=>p.Contract is not null).GroupBy(p=>p.Contract!.Key).ToDictionary(g=>g.Key,g=>g.ToArray());
            }
        }
        private readonly ConnectedCurvePlan plan;
        private readonly Dictionary<CurveKey,CurvePoints> curves;
        public TargetIndex(ConnectedCurvePlan plan)
        {this.plan=plan;curves=plan.Points.Values.GroupBy(p=>p.Key.Curve).ToDictionary(g=>g.Key,g=>new CurvePoints(g));}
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
