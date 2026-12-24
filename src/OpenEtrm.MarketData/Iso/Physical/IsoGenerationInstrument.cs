using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Physical;

[EconomicDefinition("iso_generation_v1")]
public sealed record IsoGenerationInstrument : SidedInstrument
{
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    public IsoDayAheadEnergySide DayAhead => (IsoDayAheadEnergySide)Sides[0].Side;
    public IsoRealTimeDeviationSide RealTime => (IsoRealTimeDeviationSide)Sides[1].Side;
    public override ReferenceKey Currency => DayAhead.Position.Market.Currency;
    public override Quantity UnitQuantity => DayAhead.UnitQuantity;
    public override bool SupportsWholePosition => true;
    public override bool SupportsQuantityScaling => false;
    internal override bool SupportsSettlement => false;
    public override DefinitionIdentity PricingBindingIdentity => DayAhead.PricingBindingIdentity;

    public IsoGenerationInstrument(Guid id, IsoDayAheadEnergySide dayAhead, IsoRealTimeDeviationSide realTime)
        : base(id, [new(dayAhead, One), new(realTime, One)])
    {
        if (dayAhead.Id == realTime.Id || dayAhead.Position != realTime.Position ||
            !ReferenceEquals(dayAhead.Evidence, realTime.Evidence))
            throw new MarketDataException("iso_generation_binding",
                "Use two distinct generation Sides with one position and one shared evidence window.");
    }

    public override UnitPricingContract Declare(UnitValuationContext context)
    {
        if (context is null || context.Measure != ValuationMeasure.PresentValue)
            throw new MarketDataException("valuation_measure", "A whole generation position implements present value only.");
        return new(Id, "iso_generation_pv_v1", DependenciesAt(context.Snapshot), UnitQuantity.Specification, Currency)
            { Time = ValuationTimeDependency.Pinned };
    }

    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle) => Declare(context);

    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null)
            throw new MarketDataException("settlement_scope", "A generation position does not accept external swap settlement state.");
    }
}
