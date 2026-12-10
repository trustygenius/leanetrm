using System.Collections.Immutable;
using OpenEtrm.MarketData.CustomCurves;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Trading;

// One operation owns the pinned provider. Unit contexts add the instrument's
// declaration fence; books remain independent of the curve implementation.
public abstract class PreparedValuationEnvironment
{
    public abstract MarketSnapshot Snapshot{get;}
    public abstract string ScenarioId{get;}
    public abstract DateTimeOffset CalculationAt{get;}
    internal virtual DateTimeOffset LifecycleAt=>Snapshot.ValuationAt;
    internal virtual bool IsLifecycleProjection=>false;
    public abstract string? ClockPolicy{get;}
    internal abstract SignedRatio Volatility(VolatilityInput input);
    internal abstract ImmutableHashSet<Guid> ShiftedVolatilityInputs{get;}
    internal abstract ImmutableHashSet<Guid> ShiftedVolatilitySurfaces{get;}
    internal abstract ImmutableHashSet<(Guid SurfaceId,Options.SurfaceSliceKey Slice)> ShiftedVolatilitySlices{get;}
    internal abstract ImmutableHashSet<(Guid SurfaceId,DateOnly BucketMonth)> ShiftedVolatilityBuckets{get;}
    internal virtual ExactDecimal RateOffset(CurveKey curve)=>default;
    internal virtual ImmutableHashSet<CurveKey> ShiftedRateCurves=>[];
    internal bool SameRateScenario(PreparedValuationEnvironment prior)=>
        ShiftedRateCurves.Union(prior.ShiftedRateCurves).All(c=>RateOffset(c)==prior.RateOffset(c));
    internal bool SameDiscounts(PreparedValuationEnvironment prior,ImmutableArray<DiscountInput> inputs)=>
        SameRateScenario(prior)||inputs.All(input=>Discount(input).RateDefinition is not {} d||RateOffset(d.Curve)==prior.RateOffset(d.Curve));
    internal virtual SignedRatio FxRate(Fx.FxRateInput input)=>
        throw new MarketDataException("fx_bundle_missing","FX rate resolution requires a prepared valuation environment with explicitly bound FX tables.");
    internal virtual bool SameFxScenario(PreparedValuationEnvironment prior)=>true;
    internal bool SameFxInputs(PreparedValuationEnvironment prior,ImmutableArray<Fx.FxRateInput> inputs)=>
        inputs.IsDefaultOrEmpty||SameFxScenario(prior)||inputs.All(input=>FxRate(input)==prior.FxRate(input));
    internal void RequireInputs(IEnumerable<UnitPricingContract> declarations)
    {
        var contracts=declarations.ToArray();
        foreach(var contract in contracts)
        {
            contract.RequireInputs();contract.Time.Require(LifecycleAt,CalculationAt);
            foreach(var discount in contract.DiscountInputs)Discount(discount);
            foreach(var fx in contract.FxInputs)_=FxRate(fx);
        }
        if(!ShiftedRateCurves.IsEmpty)
        {
            var declaredRates=contracts.SelectMany(c=>c.DiscountInputs).Select(Discount).Where(d=>d.RateDefinition is not null)
                .Select(d=>d.RateDefinition!.Curve).ToHashSet();
            if(ShiftedRateCurves.Any(c=>!declaredRates.Contains(c)))
                throw new MarketDataException("risk_dependency","The yield curve is outside the declared discount input closure.");
        }
        var declared=contracts.SelectMany(c=>c.Volatility).GroupBy(v=>v.Id).ToDictionary(g=>g.Key,g=>
        {
            if(g.Distinct().Count()!=1)throw new MarketDataException("risk_dependency","A volatility identity cannot have conflicting calibration inputs.");
            return g.First();
        });
        foreach(var id in ShiftedVolatilityInputs)
            if(!declared.ContainsKey(id))
                throw new MarketDataException("risk_dependency","The volatility input is outside the declared valuation closure.");
        var surfaces=declared.Values.Where(v=>v.SurfaceId.HasValue).Select(v=>v.SurfaceId!.Value).ToHashSet();
        foreach(var surfaceId in ShiftedVolatilitySurfaces)
            if(!surfaces.Contains(surfaceId))
                throw new MarketDataException("risk_dependency","The volatility surface is outside the declared valuation closure.");
        var shiftedSlices=ShiftedVolatilitySlices;
        if(!shiftedSlices.IsEmpty)
        {
            var slices=declared.Values.Where(v=>v.SurfaceId.HasValue&&v.Transport is not null)
                .SelectMany(v=>v.Transport!.AffectedSlices().Select(slice=>(v.SurfaceId!.Value,slice))).ToHashSet();
            foreach(var slice in shiftedSlices)
                if(!slices.Contains(slice))
                    throw new MarketDataException("risk_dependency","The volatility surface slice is outside the declared valuation closure.");
        }
        var shiftedBuckets=ShiftedVolatilityBuckets;
        if(!shiftedBuckets.IsEmpty)
        {
            var buckets=declared.Values.Where(v=>v.SurfaceId.HasValue&&v.BucketMonth.HasValue)
                .Select(v=>(v.SurfaceId!.Value,v.BucketMonth!.Value)).ToHashSet();
            foreach(var bucket in shiftedBuckets)
                if(!buckets.Contains(bucket))
                    throw new MarketDataException("risk_dependency","The curve volatility bucket month is outside the declared valuation closure.");
        }
        foreach(var input in declared.Values)_=Volatility(input);
    }
    // Pre-validated volatility closure built once on a parent market so child
    // curve/vol bumps validate only newly shifted or sticky-transported inputs.
    internal sealed class ValidatedInputClosure
    {
        internal object ParentMarketIdentity { get; }
        internal bool HasVolatility { get; }
        internal Dictionary<Guid,VolatilityInput> VolatilitiesById { get; }
        internal Dictionary<Guid,ImmutableArray<VolatilityInput>> VolatilitiesBySurface { get; }
        internal HashSet<(Guid SurfaceId,Options.SurfaceSliceKey Slice)> DeclaredSlices { get; }
        internal HashSet<(Guid SurfaceId,DateOnly BucketMonth)> DeclaredBuckets { get; }
        internal Dictionary<int,ImmutableArray<VolatilityInput>> StickyVolatilitiesByNode { get; }
        internal ImmutableArray<VolatilityInput> UnboundStickyVolatilities { get; }
        internal ValidatedInputClosure(PreparedValuationEnvironment parent,IEnumerable<UnitPricingContract> declarations)
        {
            ParentMarketIdentity=parent.Identity;
            var byId=new Dictionary<Guid,VolatilityInput>();
            foreach(var contract in declarations)
                foreach(var vol in contract.Volatility)
                    byId.TryAdd(vol.Id,vol);
            VolatilitiesById=byId;
            HasVolatility=byId.Count>0;
            if(!HasVolatility)
            {
                VolatilitiesBySurface=[];
                DeclaredSlices=[];
                DeclaredBuckets=[];
                StickyVolatilitiesByNode=[];
                UnboundStickyVolatilities=[];
                return;
            }
            var bySurface=new Dictionary<Guid,List<VolatilityInput>>();
            var slices=new HashSet<(Guid,Options.SurfaceSliceKey)>();
            var buckets=new HashSet<(Guid,DateOnly)>();
            var byNode=new Dictionary<int,List<VolatilityInput>>();
            var unbound=ImmutableArray.CreateBuilder<VolatilityInput>();
            foreach(var vol in byId.Values)
            {
                if(vol.SurfaceId is {} sid)
                {
                    if(!bySurface.TryGetValue(sid,out var list))bySurface.Add(sid,list=[]);
                    list.Add(vol);
                    if(vol.Transport is not null)
                        foreach(var slice in vol.Transport.AffectedSlices())slices.Add((sid,slice));
                    if(vol.BucketMonth is {} month)buckets.Add((sid,month));
                }
                if(vol.Transport is {Underlying: {} underlying}&&parent.TryGetDependencyNode(underlying,out var node))
                {
                    if(!byNode.TryGetValue(node,out var list))byNode.Add(node,list=[]);
                    list.Add(vol);
                }
                else if(parent.HasStickyMoneynessVolatility&&
                    vol.SourceKind!=VolatilityInput.CurveTermStructureSource&&
                    vol.Transport?.CoordinateKind!=Options.SurfaceCoordinateKind.AtmForward)
                {
                    unbound.Add(vol);
                }
            }
            VolatilitiesBySurface=bySurface.ToDictionary(p=>p.Key,p=>p.Value.ToImmutableArray());
            DeclaredSlices=slices;
            DeclaredBuckets=buckets;
            StickyVolatilitiesByNode=byNode.ToDictionary(p=>p.Key,p=>p.Value.ToImmutableArray());
            UnboundStickyVolatilities=unbound.ToImmutable();
        }
        private ValidatedInputClosure(object parentMarketIdentity,ValidatedInputClosure source)
        {
            ParentMarketIdentity=parentMarketIdentity;HasVolatility=source.HasVolatility;
            VolatilitiesById=source.VolatilitiesById;VolatilitiesBySurface=source.VolatilitiesBySurface;
            DeclaredSlices=source.DeclaredSlices;DeclaredBuckets=source.DeclaredBuckets;
            StickyVolatilitiesByNode=source.StickyVolatilitiesByNode;UnboundStickyVolatilities=source.UnboundStickyVolatilities;
        }
        internal ValidatedInputClosure WithParent(PreparedValuationEnvironment parent)=>new(parent.Identity,this);
    }
    internal void RequireChildInputs(PreparedValuationEnvironment parent,ImmutableArray<ImmutableArray<UnitPricingContract>> contracts,ValidatedInputClosure? validated)
    {
        if(validated is null||!SameRateScenario(parent)||!SameFxScenario(parent)||!ReferenceEquals(validated.ParentMarketIdentity,parent.Identity)||!Compatible(parent)||
            CalculationAt!=parent.CalculationAt||LifecycleAt!=parent.LifecycleAt||ClockPolicy!=parent.ClockPolicy)
        {RequireInputs(contracts.SelectMany(g=>g));return;}
        HashSet<Guid>? newVolInputs=null;
        HashSet<Guid>? newVolSurfaces=null;
        HashSet<(Guid SurfaceId,Options.SurfaceSliceKey Slice)>? newVolSlices=null;
        HashSet<(Guid SurfaceId,DateOnly BucketMonth)>? newVolBuckets=null;
        if(!TryGetChangedVolatilitySince(parent,ref newVolInputs,ref newVolSurfaces,ref newVolSlices,ref newVolBuckets))
        {RequireInputs(contracts.SelectMany(g=>g));return;}
        if(newVolInputs is not null)
            foreach(var id in newVolInputs)
                if(!validated.VolatilitiesById.ContainsKey(id))
                    throw new MarketDataException("risk_dependency","The volatility input is outside the declared valuation closure.");
        if(newVolSurfaces is not null)
            foreach(var surfaceId in newVolSurfaces)
                if(!validated.VolatilitiesBySurface.ContainsKey(surfaceId))
                    throw new MarketDataException("risk_dependency","The volatility surface is outside the declared valuation closure.");
        if(newVolSlices is not null)
            foreach(var slice in newVolSlices)
                if(!validated.DeclaredSlices.Contains(slice))
                    throw new MarketDataException("risk_dependency","The volatility surface slice is outside the declared valuation closure.");
        if(newVolBuckets is not null)
            foreach(var bucket in newVolBuckets)
                if(!validated.DeclaredBuckets.Contains(bucket))
                    throw new MarketDataException("risk_dependency","The curve volatility bucket month is outside the declared valuation closure.");
        if(!validated.HasVolatility)return;
        HashSet<Guid>? checkedVols=null;
        void CheckVol(VolatilityInput input)
        {
            checkedVols??=[];
            if(checkedVols.Add(input.Id))_=Volatility(input);
        }
        if(newVolInputs is not null)
            foreach(var id in newVolInputs)CheckVol(validated.VolatilitiesById[id]);
        if(newVolSurfaces is not null)
            foreach(var surfaceId in newVolSurfaces)
                foreach(var input in validated.VolatilitiesBySurface[surfaceId])CheckVol(input);
        if(HasStickyMoneynessVolatility)
        {
            var affectedNodes=new List<int>();
            if(!TryGetAffectedGraphNodes(parent,affectedNodes))
            {
                foreach(var input in validated.VolatilitiesById.Values)CheckVol(input);
            }
            else
            {
                foreach(var node in affectedNodes)
                    if(validated.StickyVolatilitiesByNode.TryGetValue(node,out var list))
                        foreach(var input in list)CheckVol(input);
                foreach(var input in validated.UnboundStickyVolatilities)CheckVol(input);
            }
        }
    }
    internal SidePaymentFactor Discount(DiscountInput input)
    {
        var selected=input.Source??Snapshot;
        RequireDiscountSource(selected);
        var factors=input.Provider.ResolveForValuation([input.Payment],selected,CalculationAt,ClockPolicy);
        if(factors.IsDefault||factors.Length!=1||factors[0] is null||factors[0].Payment!=input.Payment||
            !factors[0].Snapshot.HasSameInputs(selected)||factors[0].DiscountFactor.CompareTo(default)<=0)
            throw new MarketDataException("risk_dependency","A discount provider must return its exact declared payment and retained source context.");
        var factor=factors[0];
        if(factor.RateDefinition is {ParallelShift:var supplied}&&supplied!=default)
            throw new MarketDataException("risk_dependency","Discount providers must supply original retained rates; shifts belong to the scenario.");
        if(factor.Source==DiscountFactorSource.CurrencyDefault&&factor.RateDefinition is null)
            throw new MarketDataException("discount_curve","Currency-default discounting requires its retained rate evidence.");
        if(!factor.HasValidPaymentDayTerms(CalculationAt))
            throw new MarketDataException("risk_dependency","A discount factor must retain its exact calculation clock and payment timing.");
        if(factor.RateDefinition is {} definition&&(CalculationAt==selected.ValuationAt||definition.Timing is not null||definition.CurveTerms is not null))
        {
            if(definition.Timing is {} timing&&timing.CalculationAt!=CalculationAt)
                throw new MarketDataException("discount_timing","Exact-instant evidence must retain this calculation instant.");
            definition.Require(factor,CalculationAt);
        }
        if(factor.RateDefinition is {} rate&&RateOffset(rate.Curve) is var shift&&shift!=default)
        {
            if(factor.ClockRoll is not null&&rate.Timing is null)
                throw new MarketDataException("scenario_rate_clock","A rolled rate shock requires exact-instant curve geometry.");
            var moved=rate with{ParallelShift=shift};
            factor=factor with{RateDefinition=moved,DiscountFactor=moved.Factor([..rate.Pillars.Select(p=>RateCurveMath.DecimalRate(p.Observation.Value,rate.Conventions.MarkUnit))])};
            moved.Require(factor,CalculationAt);
        }
        return factor;
    }
    internal virtual void RequireDiscountSource(MarketSnapshot selected)
    {
        if(!selected.HasSameInputs(Snapshot))
            throw new MarketDataException("risk_dependency","An explicit discount source requires its exact independently admitted snapshot and calculation context.");
    }
    public abstract string NumericalPolicy{get;}
    internal abstract object Identity{get;}
    internal abstract CurveBuild? Authority{get;}
    internal virtual CurveBuild? NativeIntervalScenario=>null;
    internal virtual CurveBuild? NativeProgramBasis=>null;
    internal virtual int GraphNodeCount=>0;
    internal virtual bool HasStickyMoneynessVolatility=>false;
    internal virtual bool TryGetDependencyNode(CurveRequest request,out int node){node=-1;return false;}
    internal virtual bool TryGetAffectedGraphNodes(PreparedValuationEnvironment prior,List<int> nodes)=>false;
    internal virtual bool TryGetChangedVolatilitySince(PreparedValuationEnvironment prior,ref HashSet<Guid>? inputs,ref HashSet<Guid>? surfaces,
        ref HashSet<(Guid SurfaceId,Options.SurfaceSliceKey Slice)>? slices,ref HashSet<(Guid SurfaceId,DateOnly BucketMonth)>? buckets)=>false;
    internal abstract ExactUnitPrice Price(CurveRequest request,CancellationToken cancellation);
    internal abstract void RequirePriceSource(Calculation.CapturedPriceSource source,CancellationToken cancellation);
    internal virtual UnitPrice WorkingPrice(CurveRequest request,CancellationToken cancellation)=>Price(request,cancellation).ToUnitPriceExact();
    internal abstract ImmutableHashSet<ObservationKey> Lineage(CurveRequest request,CancellationToken cancellation);
    internal abstract ImmutableArray<QuoteFactor> Factors(ImmutableArray<CurveRequest> requests,CancellationToken cancellation);
    internal abstract bool Compatible(PreparedValuationEnvironment prior);
    internal abstract bool Unchanged(PreparedValuationEnvironment prior,ImmutableArray<CurveRequest> requests,CancellationToken cancellation);
    internal abstract SideValuationContext Context(ISideDiscounting? discounting,ImmutableArray<CurveRequest> dependencies,CancellationToken cancellation,PricingInputs? inputs=null);
    internal PreparedValuationEnvironment(){}
}
