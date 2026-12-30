using System.Collections.Immutable;
using OpenEtrm.MarketData.Risk;

namespace OpenEtrm.MarketData.Trading;

// One unit of a commodity that is owned and in store, worth the selected published price. Who owns it, where it lies and how much
// is left belong to the holding, never to this definition.
[EconomicDefinition("owned_stock_v1")]
public sealed record OwnedStockInstrument : SidedInstrument
{
    [IdentityField] public CurveRequest Mark { get; }
    [IdentityField] public ReferenceKey QuantitySpecification { get; }
    [IdentityField] public ReferenceKey ValueCurrency { get; }
    public override Quantity UnitQuantity => new(ExactDecimal.Parse("1"), QuantitySpecification);
    public override ReferenceKey Currency => ValueCurrency;
    public override bool SupportsQuantityScaling => true;
    internal override bool SupportsSettlement => false;
    public OwnedStockSide StockSide => (OwnedStockSide)Sides[0].Side;

    public OwnedStockInstrument(Guid id, CurveRequest mark, ReferenceKey quantity, ReferenceKey currency)
        : base(id, [new(new OwnedStockSide(id, mark, quantity, currency), ExactDecimal.Parse("1"))])
    { Mark = mark; QuantitySpecification = quantity; ValueCurrency = currency; }

    // Everybody who owns stock at one published price holds the same unit definition.
    public static OwnedStockInstrument At(CurveRequest mark, ReferenceKey quantity, ReferenceKey currency) => new(ContractIdentity.FromCanonical(
        $"owned_stock_v1:{mark.Curve.Revision.CatalogId:D}:{mark.Curve.Revision.RevisionId:D}:{mark.Curve.Code}:{mark.Contract.Id:D}:" +
        $"{quantity.Revision.CatalogId:D}:{quantity.Revision.RevisionId:D}:{quantity.Code}:{currency.Code}"), mark, quantity, currency);
    // The holding of whatever one booked instrument delivered into store, apart from the contract and its cash.
    public static Guid Holding(Guid booked) => ContractIdentity.FromCanonical($"owned_stock_holding_v1:{booked:D}");

    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not null) throw new MarketDataException("owned_stock_state", "Owned stock takes its quantity from the holding and accepts no other held state.");
    }
    public override UnitPricingContract Declare(UnitValuationContext context) => new(Id, OwnedStockSide.ModelVersion, [Mark], QuantitySpecification, Currency)
        { Time = ValuationTimeDependency.Independent };
    internal override UnitPricingContract DeclareScope(UnitValuationContext context, bool lifecycle) => Declare(context);
}

[EconomicDefinition("owned_stock_side_v1")]
public sealed record OwnedStockSide : ValueSide
{
    public const string ModelVersion = "owned_stock_side_pv_v1";
    [IdentityField] public CurveRequest Mark { get; }
    [IdentityField] public ReferenceKey QuantitySpecification { get; }
    [IdentityField] public ReferenceKey ValueCurrency => Currency;

    public OwnedStockSide(Guid id, CurveRequest mark, ReferenceKey quantity, ReferenceKey currency)
        : base(id, currency, new(ExactDecimal.Parse("1"), quantity), ModelVersion, [new(0, ComponentKind.Holding, null, null, null, null, mark)])
    {
        Money.RequireKey(quantity);
        if (string.IsNullOrWhiteSpace(mark.Curve.Code) || mark.Contract.Id == Guid.Empty || mark.Contract.Revision != mark.Curve.Revision || quantity.Revision != currency.Revision)
            throw new MarketDataException("owned_stock_terms", "Select one exact published price, quantity and currency for owned stock.");
        Mark = mark; QuantitySpecification = quantity;
    }
    protected override ImmutableArray<ScheduleRowValue> Evaluate(SideValuationContext context, IReadOnlyList<ScheduleRow> rows)
    {
        var price = context.Inputs.ExactPrice(Mark);
        if (price.Unit.Quantity != QuantitySpecification || price.Unit.Currency != Currency)
            throw new MarketDataException("owned_stock_unit", "The price of owned stock must be quoted in its exact quantity and currency.");
        var amount = price.ExactTimes(UnitQuantity);
        return [Value(rows[0], amount, amount, context.UnitEvaluation.CalculationAt, price)];
    }
}
