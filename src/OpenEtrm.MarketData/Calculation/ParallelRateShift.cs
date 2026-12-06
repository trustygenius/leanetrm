using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Calculation;

/// <summary>A parallel additive shift to every annual zero-rate tenor, in decimal rates.
/// The curve retains its own compounding, day count, interpolation and extrapolation.</summary>
public sealed record ParallelRateShift(CurveKey Curve,ExactDecimal Size,string Policy)
{
    public const string Convention="parallel_annual_zero_rate_additive_v1";
    public static void Require(ImmutableArray<ParallelRateShift> shifts)
    {
        if(shifts.IsDefault||shifts.Any(s=>s is null||s.Curve.Revision.CatalogId==Guid.Empty||s.Curve.Revision.RevisionId==Guid.Empty||
            string.IsNullOrWhiteSpace(s.Curve.Code)||s.Size==default||s.Policy!=Convention)||
            shifts.Select(s=>s.Curve).Distinct().Count()!=shifts.Length)
            throw new MarketDataException("scenario_rate","State distinct exact yield curves with nonzero parallel decimal annual-rate shifts.");
    }
}

/// <summary>Rebuilds ordinary payment discounts under a rate scenario while retaining observed inputs.</summary>
public sealed class ParallelRateDiscounting:ISideDiscounting
{
    private readonly ISideDiscounting parent;
    private readonly ImmutableDictionary<CurveKey,ExactDecimal> shifts;
    public ParallelRateDiscounting(ISideDiscounting parent,ImmutableArray<ParallelRateShift> shifts)
    {
        ArgumentNullException.ThrowIfNull(parent);ParallelRateShift.Require(shifts);
        this.parent=parent;this.shifts=shifts.ToImmutableDictionary(s=>s.Curve,s=>s.Size);
    }
    public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments,MarketSnapshot snapshot)=>
        Apply(parent.Resolve(payments,snapshot));
    public ImmutableArray<SidePaymentFactor> ResolveForValuation(ImmutableArray<SidePaymentKey> payments,MarketSnapshot snapshot,
        DateTimeOffset calculationAt,string? clockPolicy)=>Apply(parent.ResolveForValuation(payments,snapshot,calculationAt,clockPolicy));
    private ImmutableArray<SidePaymentFactor> Apply(ImmutableArray<SidePaymentFactor> factors)=>[..factors.Select(factor=>
    {
        if(factor.RateDefinition is not {} definition||!shifts.TryGetValue(definition.Curve,out var shift))return factor;
        if(factor.ClockRoll is not null&&definition.Timing is null)
            throw new MarketDataException("scenario_rate_clock","A parallel rate shock on a rolled discount requires retained exact-instant curve geometry.");
        var moved=definition with{ParallelShift=definition.ParallelShift+shift};
        return factor with{RateDefinition=moved,DiscountFactor=moved.Factor([..definition.Pillars.Select(p=>RateCurveMath.DecimalRate(p.Observation.Value,definition.Conventions.MarkUnit))])};
    })];
}
