using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Physical;

// Delivery and evidence windows use the same half-open operating dates as PowerHours.
[EconomicDefinition("iso_generation_terms_v1")]
public sealed record IsoGenerationTerms
{
    public IsoMarketContract Market { get; }
    public PowerClock Clock { get; }
    [IdentityField] public ReferenceKey MarketKey => new(Market.Reference, Market.Code);
    [IdentityField] public string ClockFingerprint => Clock.Fingerprint;
    [IdentityField] public Guid NodeId { get; }
    [IdentityField] public ReferenceKey Resource { get; }
    [IdentityField] public DateOnly From { get; }
    [IdentityField] public DateOnly To { get; }
    [IdentityField] public ReferenceKey PositionUnit { get; }
    [IdentityField] public string SettlementPolicy { get; }
    [IdentityField] public IsoPriceMeasure Measure { get; }
    [IdentityField] public PaymentRule Payment { get; }
    public SideCalendarPolicy Calendars { get; }

    public IsoGenerationTerms(IsoMarketContract market, PowerClock clock, Guid nodeId, ReferenceKey resource,
        DateOnly from, DateOnly to, ReferenceKey positionUnit, string settlementPolicy, IsoPriceMeasure measure,
        PaymentRule payment, SideCalendarPolicy calendars)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(payment);
        ArgumentNullException.ThrowIfNull(calendars);
        if (market.Code != "pjm" || clock.Id != "America/New_York" || market.DaSettlementMinutes != 60 ||
            market.RtPhysicalSettlementMinutes != 5 || market.LmpStructure != IsoLmpStructure.EnergyCongestionLoss)
            throw new MarketDataException("iso_generation_market",
                $"Market '{market.Code}' requires a qualified physical settlement contract. Only hourly/five-minute PJM is supported.");
        if (measure != IsoPriceMeasure.TotalLmp)
            throw new MarketDataException("iso_generation_measure", "PJM generation settles on total LMP.");
        Money.RequireKey(resource);
        Money.RequireKey(positionUnit);
        if (nodeId == Guid.Empty || resource.Revision != market.Reference || positionUnit.Revision != market.Reference ||
            from >= to || from.Year < 2000 || to.Year > 2100 || settlementPolicy != "iso_energy_two_settlement_v1")
            throw new MarketDataException("iso_generation_terms",
                "Supply a settlement node, resource, whole-position unit, supported operating dates and two-settlement policy.");
        calendars.RequirePurposes(false, false, payment.Calendar is not null);
        Market = market;
        Clock = clock;
        NodeId = nodeId;
        Resource = resource;
        From = from;
        To = to;
        PositionUnit = positionUnit;
        SettlementPolicy = settlementPolicy;
        Measure = measure;
        Payment = payment;
        Calendars = calendars;
    }

    internal PowerInterval[] DayAhead(DateOnly day) =>
        Market.CompileDayAheadIntervals(day, day.AddDays(1), Clock, TimeOfUse.All(Market.DaSettlementMinutes), []);

    internal PowerInterval[] RealTime(DateOnly day) =>
        Market.CompileRealTimePhysicalIntervals(day, day.AddDays(1), Clock, []);
}

[EconomicDefinition("iso_generation_deviation_terms_v1")]
public sealed record IsoDeviationTerms(
    [property: IdentityField] string AwardProfile,
    [property: IdentityField] string MeterGrid,
    [property: IdentityField] MeterDeadline Deadline,
    [property: IdentityField] string MeterRange,
    [property: IdentityField] string ExpectedOutput,
    [property: IdentityField] string PendingRule,
    [property: IdentityField] string ContractRule,
    [property: IdentityField] CurveKey? Mark)
{
    internal void Validate()
    {
        if (AwardProfile != "da_award_flat_within_interval_v1" || MeterGrid != "native_interval_meter_v1" ||
            Deadline is not { Version: AssetVolumes.DeadlineVersion, OffsetMinutes: >= 0 and <= 129600 } ||
            MeterRange is not ("net_output_nonnegative_v1" or "signed_net_output_v1") ||
            ExpectedOutput != "instruction_else_award_capped_by_available_v1" ||
            PendingRule is not ("gap_until_actual_v1" or "estimate_until_meter_deadline_v1") ||
            ContractRule != (Mark is null ? "none" : "operating_day_contract_v1"))
            throw new MarketDataException("iso_generation_policy",
                "Choose explicit supported rules for award shares, meter readings, expected output and the real-time mark.");
    }
}
