using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Trading;

public abstract record IntervalPhysicalSide : Side
{
    [IdentityField]public override PpaSideTerms Terms { get; }
    internal override bool IsNativeIntervalSide => true;
    protected IntervalPhysicalSide(Guid id,PpaSideTerms terms,SideCalendarPolicy calendarPolicy):base(id,calendarPolicy)
    {
        Terms=terms??throw PpaErrors.Error("ppa_side","side","Explicit side terms are required.");
        CalendarPolicy.RequireInterval(terms,false);
    }
    public override ImmutableArray<CurveRequest> Dependencies=>throw PpaErrors.Error("ppa_context","dependencies","Prepare the exact interval inputs before declaring dependencies.");
    public override IntervalSideSchedule GenerateSchedule()=>new(this);
    public override IntervalSideValuation PV(SideValuationContext context)=>(IntervalSideValuation)GenerateSchedule().Evaluate(context);
}
[EconomicDefinition("power_physical_side_v3")]
public sealed record PowerPhysicalSide:IntervalPhysicalSide,IEconomicContractVersionProvider
{
    [IdentityField]public ReferenceKey Location { get; }
    // The market whose prices the delivery is worth. A contract may name none, and is then priced by the location's first curve.
    [IdentityField(Optional=true)]public PowerMarket? Market { get; }
    string IEconomicContractVersionProvider.EconomicContractVersion => Market is null ? "power_physical_side_v3" : "power_physical_side_v4";
    internal override IntervalSchedulePrice IntervalSchedulePrice => new LocationIntervalSchedulePrice(ValuedAttribute.Energy, Location);
    internal override string ScheduleFamily => "power";
    internal override bool IsSingleAmountNativeColumn => true;
    internal override (string BindingKind, string Attribute)? NativePhysicalPriceBinding => ("location", PhysicalPriceCoordinate.For(ValuedAttribute.Energy, Market));
    internal override ReferenceKey? PhysicalLocation => Location;
    public PowerPhysicalSide(Guid id,PpaSideTerms terms,ReferenceKey location,SideCalendarPolicy calendarPolicy,PowerMarket? market=null):base(id,terms,calendarPolicy)
    {
        Money.RequireKey(location);Location=location;
        if(market is {} named)_=PowerMarkets.Code(named);
        Market=market;
    }
}
[EconomicDefinition("ppa_certificate_delivery_v3")]
public sealed record CertificateDeliverySide:IntervalPhysicalSide
{
    [IdentityField]public ReferenceKey CertificateQuantity { get; }
    [IdentityField]public ExactDecimal Conversion { get; }
    [IdentityField]public string Eligibility { get; }
    [IdentityField]public string Holding { get; }
    [IdentityField]public string Disposition { get; }
    internal override IntervalSchedulePrice IntervalSchedulePrice => new LocationIntervalSchedulePrice(ValuedAttribute.Certificate, null);
    internal override string ScheduleFamily => "certificate";
    internal override string NativeScheduleLifecycle(ScheduleLifecycleSelection selection) => "certificate_holding_v1";
    internal override bool UsesSourcePerComponentLookup => true;
    internal override (string BindingKind, string Attribute)? NativePhysicalPriceBinding => ("quantity_source", "certificate");
    internal override (ReferenceKey OutputQuantity, ExactDecimal Conversion, string Implementation)? NativeQuantityTransform => (CertificateQuantity, Conversion, "certificate_per_energy_v1");
    public CertificateDeliverySide(Guid id,PpaSideTerms terms,ReferenceKey certificateQuantity,ExactDecimal conversion,string eligibility,string holding,string disposition,SideCalendarPolicy calendarPolicy):base(id,terms,calendarPolicy)
    {
        if(conversion.CompareTo(default)<=0 || eligibility!="asset_generation_at_stage_v1" || holding!="held_at_current_vintage_mark_v1" || disposition!="none_recorded_v1" || terms.Quantity is not VolumeQuantity)
            throw PpaErrors.Error("ppa_term_unsupported","certificate","Select asset generation, positive conversion, current vintage holdings and explicit no-disposition policy.");
        Money.RequireKey(certificateQuantity);CertificateQuantity=certificateQuantity;Conversion=conversion;Eligibility=eligibility;Holding=holding;Disposition=disposition;
    }
}
[EconomicDefinition("ppa_capacity_delivery_v3")]
public sealed record CapacityDeliverySide:IntervalPhysicalSide
{
    [IdentityField]public ReferenceKey CapacityQuantity { get; }
    [IdentityField]public string Rule { get; }
    internal override IntervalSchedulePrice IntervalSchedulePrice => new LocationIntervalSchedulePrice(ValuedAttribute.Capacity, null);
    internal override string ScheduleFamily => "capacity";
    internal override bool AllowsAccreditedCapacity => true;
    internal override (string BindingKind, string Attribute)? NativePhysicalPriceBinding => ("asset", "capacity");
    public CapacityDeliverySide(Guid id,PpaSideTerms terms,ReferenceKey capacityQuantity,string rule,SideCalendarPolicy calendarPolicy):base(id,terms,calendarPolicy)
    {
        if(rule!="mw_day_per_operating_day_v1" || terms.Quantity is not AccreditedQuantity)throw PpaErrors.Error("ppa_term_unsupported","capacity","Select whole-month accredited MW-day quantities explicitly.");
        Money.RequireKey(capacityQuantity);CapacityQuantity=capacityQuantity;Rule=rule;
    }
}

internal sealed record IntervalSideContext(IntervalValuationSession Session,PpaInstrument Instrument,DeliveryCoverage Coverage,
    PpaScheduleGraph Graph,ScheduleGraphSession Values,ImmutableArray<SidePaymentFactor> Factors,CancellationToken Cancellation) : IIntervalSideEvaluator
{
    public SideValuation Evaluate(Side side, SideValuationContext context) =>
        Session.Evaluate(side, Instrument, Coverage, context);
}
