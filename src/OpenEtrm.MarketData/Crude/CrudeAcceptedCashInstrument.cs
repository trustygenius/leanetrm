using System.Collections.Immutable;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Crude;

// The cash on accepted barrels of one booked crude trade. It keeps the trade's own sealed cash programs and leaves out delivery,
// because those barrels are now owned or gone. A price that is still floating therefore moves this cash, and a fixed one does not.
[EconomicDefinition("crude_accepted_cash_v1")]
public sealed record CrudeAcceptedCashInstrument : RetainedProgramInstrument<RetainedCrudeMember>
{
    [IdentityField] public override ImmutableArray<RetainedCrudeMember> Members { get; }
    [IdentityField] public CrudeValuationAssignment Assignment { get; }
    [IdentityField] public ImmutableArray<AssessmentPriceLookup> Assessments { get; }
    public ImmutableArray<SchedulePriceTerm> ActivePrices => [..Assessments.Select(SchedulePriceTerm.FromAssessment)];
    public override ReferenceKey Currency => Assignment.Quote.Currency;
    public override Quantity UnitQuantity => new(ExactDecimal.Parse("1"), Assignment.Quantity.Key);
    public override DefinitionIdentity PricingBindingIdentity => DefinitionIdentity.For(Assignment);

    internal CrudeAcceptedCashInstrument(RetainedCrudeInstrument booked)
        : base(ContractIdentity.FromCanonical($"crude_accepted_cash_v1:{booked.Id:D}"), [..booked.Members.Skip(1)], booked.UnitQuantity, booked.Currency)
    { Members = [..booked.Members.Skip(1)]; Assignment = booked.Assignment; Assessments = booked.Assessments; }

    public override void ValidateBinding(Quantity quantity, OpenEtrm.MarketData.Power.DeliveryCoverage? coverage)
    {
        base.ValidateBinding(quantity, coverage);
        if (quantity is null || quantity.Specification != UnitQuantity.Specification || quantity.Amount.CompareTo(default) <= 0)
            throw new MarketDataException("crude_quantity", "Select a positive accepted total in the exact retained standard-volume specification.");
    }
    public override void ValidateValuationState(IBindingValuationState? state)
    {
        if (state is not AcceptedCashState accepted || accepted.Quantity.Specification != UnitQuantity.Specification ||
            accepted.Settled.Length != Members.Length || accepted.Settled.Any(amount => amount.Currency != Currency))
            throw new MarketDataException("crude_held_cash", "Cash on accepted barrels requires the recorded settlement of each cash component.");
    }
    public override UnitPricingContract Declare(UnitValuationContext context) => RetainedDeclaration(new(Id, "crude_accepted_cash_pv_v1",
        SidePaymentSchedule.PriceDependencies(ActivePrices, context.Snapshot), UnitQuantity.Specification, Currency)
        { Time = ValuationTimeDependency.Pinned, ScheduleIdentity = RetainedScheduleIdentity });

    protected override ScheduleMarketSources Sources(CurveBuild basis) => ScheduleMarketSources.ForPhysicalCrude(basis, [Assignment], Assessments);
    private protected override RetainedProgramContext PrepareSides(UnitValuationContext context, CurveBuild basis, CurveBuild scenario)
    {
        ValidateValuationState(context.BindingState);
        var accepted = (AcceptedCashState)context.BindingState!;
        return base.PrepareSides(context, basis, scenario) with { Held = new(accepted, [..Members.Select((member, slot) =>
            accepted.Settled[slot].Scale(member.Coefficient).DivideBy(accepted.Quantity.Amount))]) };
    }
}
