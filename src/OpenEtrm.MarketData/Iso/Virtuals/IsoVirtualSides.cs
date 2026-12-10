using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.MarketData.Iso.Virtuals;

public sealed record IsoVirtualHourLine(
    DateTimeOffset HourStartUtc,
    DateTimeOffset HourEndUtc,
    DateOnly OperatingDate,
    int HourBeginning,
    int Occurrence,
    ExactDecimal ClearedMw,
    ExactUnitPrice ClearedDaPrice,
    ExactUnitPrice RtPrice,
    IsoVirtualRtPriceSource RtPriceSource,
    ExactMoney DaCash,
    ExactMoney RtCash,
    ExactMoney DartPnl,
    bool IsSettled);

public sealed record IsoVirtualSideSchedule : SideSchedule
{
    private readonly Func<SideValuationContext, SideValuation> evaluator;
    private readonly Func<MarketSnapshot, ImmutableArray<CurveRequest>> dependenciesAt;
    private readonly ImmutableArray<CurveRequest> dependencies;

    public override ImmutableArray<CurveRequest> Dependencies => dependencies;
    public override IReadOnlyList<ScheduleRow> Rows { get; }

    internal IsoVirtualSideSchedule(
        Guid sideId,
        ReferenceKey currency,
        Quantity unitQuantity,
        string implementation,
        ImmutableArray<ScheduleRow> rows,
        ImmutableArray<CurveRequest> dependencies,
        Func<MarketSnapshot, ImmutableArray<CurveRequest>> dependenciesAt,
        Func<SideValuationContext, SideValuation> evaluator)
        : base(sideId, currency, unitQuantity, implementation)
    {
        Rows = rows;
        this.dependencies = dependencies;
        this.dependenciesAt = dependenciesAt;
        this.evaluator = evaluator;
    }

    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot) => dependenciesAt(snapshot);
    public override SideValuation Evaluate(SideValuationContext context) => evaluator(context);
}

public sealed record IsoVirtualSideValuation : SideValuation
{
    public ImmutableArray<ScheduleRowValue> Rows { get; }
    public ImmutableArray<IsoVirtualHourLine> HourLines { get; }
    public ExactMoney RealizedCash { get; }
    public ExactMoney UnrealizedCash { get; }
    public int SettledHours { get; }
    public int UnsettledHours { get; }

    internal IsoVirtualSideValuation(
        IsoVirtualSideSchedule schedule,
        SideValuationContext context,
        ImmutableArray<ScheduleRowValue> rows,
        ExactMoney realizedCash,
        ExactMoney unrealizedCash,
        int settledHours,
        int unsettledHours,
        ImmutableArray<IsoVirtualHourLine> hourLines)
        : base(schedule, context, rows.Select(r => r.RequirePresentValue()).Aggregate((a, b) => a.Add(b)))
    {
        Rows = rows;
        RealizedCash = realizedCash;
        UnrealizedCash = unrealizedCash;
        SettledHours = settledHours;
        UnsettledHours = unsettledHours;
        HourLines = hourLines;
    }

    public override SideScheduleSnapshot InspectSchedule(string manifest, ExactDecimal scale, SignedRatio coefficient, Func<DateOnly, DateTimeOffset> boundary) =>
        SideScheduleSnapshot.FromRows(this, Rows, manifest, scale, coefficient, boundary);
}

[EconomicDefinition("iso_virtual_da_award_side_v1")]
public sealed record IsoVirtualDaAwardSide : Side
{
    public const string Implementation = "iso_virtual_da_award_side_v1";
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ConditionalWeakTable<IsoVirtualDaAwardSide, IsoVirtualSideSchedule> ScheduleCache = new();
    internal static readonly SideCalendarPolicy NeutralCalendars = new(
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        CalendarBinding.NotApplicable(),
        SideCalendarPolicy.Implementation);

    [IdentityField] public ReferenceKey IsoMarketKey { get; }
    [IdentityField] public string IsoMarketCode { get; }
    [IdentityField] public DateOnly OperatingDate { get; }
    [IdentityField] public IsoVirtualKind VirtualKind { get; }
    [IdentityField] public Guid SourceNodeId { get; }
    [IdentityField] public Guid? SinkNodeId { get; }
    [IdentityField] public DateTimeOffset PaymentAt { get; }
    [IdentityField] public ReferenceKey EnergyQuantity { get; }
    [IdentityField] public ReferenceKey Currency { get; }
    [IdentityField] public ImmutableArray<IsoVirtualHourlySlot> Slots { get; }

    public Quantity UnitQuantity { get; }
    public override ImmutableArray<CurveRequest> Dependencies => [];

    public IsoVirtualDaAwardSide(
        Guid id,
        IsoMarketContract market,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid sourceNodeId,
        Guid? sinkNodeId,
        DateTimeOffset paymentAt,
        ImmutableArray<IsoVirtualHourlySlot> orderedSlots,
        SideCalendarPolicy? calendarPolicy = null)
        : base(id, calendarPolicy ?? NeutralCalendars)
    {
        ArgumentNullException.ThrowIfNull(market);
        if (sourceNodeId == Guid.Empty)
            throw new MarketDataException("iso_virtual_node", "Virtual award requires an explicit source pricing node.");
        if (IsoVirtualPolicies.IsPathKind(virtualKind) && (sinkNodeId is null || sinkNodeId == Guid.Empty || sinkNodeId == sourceNodeId))
            throw new MarketDataException("iso_virtual_path", "Path virtual awards require distinct source and sink pricing nodes.");
        if (!IsoVirtualPolicies.IsPathKind(virtualKind) && sinkNodeId is not null)
            throw new MarketDataException("iso_virtual_node", "Single-node virtual awards must not specify a sink pricing node.");
        if (!TradingInstant.IsSupported(paymentAt))
            throw new MarketDataException("iso_virtual_payment", "Supply an explicit supported UTC payment instant.");
        if (orderedSlots.IsDefaultOrEmpty)
            throw new MarketDataException("iso_virtual_slot", "Supply at least one validated hourly slot.");

        IsoMarketKey = new ReferenceKey(market.Reference, market.Code);
        IsoMarketCode = market.Code;
        OperatingDate = operatingDate;
        VirtualKind = virtualKind;
        SourceNodeId = sourceNodeId;
        SinkNodeId = sinkNodeId;
        PaymentAt = paymentAt;
        EnergyQuantity = market.EnergyQuantity;
        Currency = market.Currency;
        Slots = orderedSlots;
        UnitQuantity = new Quantity(One, EnergyQuantity);
    }

    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot)
    {
        if (snapshot is null || !TradingInstant.IsSupported(snapshot.ValuationAt))
            throw new MarketDataException("side_context", "An explicit supported valuation snapshot is required.");
        return [];
    }

    public override SideSchedule GenerateSchedule() =>
        ScheduleCache.GetValue(this, static side => side.BuildSchedule());

    public override SideValuation PV(SideValuationContext context) => Evaluate(context);

    private IsoVirtualSideSchedule BuildSchedule()
    {
        var valueTerm = new ValueSideTerm(
            0, ComponentKind.Payment, Slots[0].HourStartUtc, Slots[^1].HourEndUtc, PaymentAt,
            new SidePaymentKey(Id, 0, PaymentAt, Currency), null);
        var row = new ScheduleRow(new ValueScheduleRow(Id, Currency, UnitQuantity, valueTerm, Implementation));
        return new IsoVirtualSideSchedule(Id, Currency, UnitQuantity, Implementation, [row], [], DependenciesAt, Evaluate);
    }

    private IsoVirtualSideValuation Evaluate(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("side_context", "Supply an explicit side valuation context.");

        var snapshot = context.Snapshot;
        var schedule = (IsoVirtualSideSchedule)GenerateSchedule();
        var row = schedule.Rows[0];
        var factor = PaymentDatePolicy.IsDue(PaymentAt, snapshot.ValuationAt)
            ? null
            : SidePaymentSchedule.ResolveFactors(context.Discounting, snapshot, [row.Key]).GetValueOrDefault(row.Key);

        var zero = ExactMoney.Zero(Currency);
        var totalUndisc = zero;
        var realizedUndisc = zero;
        var unrealizedUndisc = zero;
        var settled = 0;
        var unsettled = 0;
        var unit = Slots[0].ClearedDaPrice.Unit;
        var zeroPrice = ExactUnitPrice.FromFraction(0, 1, unit);
        var lines = ImmutableArray.CreateBuilder<IsoVirtualHourLine>(Slots.Length);
        var priceLines = ImmutableArray.CreateBuilder<PriceComponent>(Slots.Length);

        foreach (var slot in Slots)
        {
            var daPrice = ExactUnitPrice.FromPrice(slot.ClearedDaPrice);
            var qMwh = new Quantity(slot.ClearedMw, EnergyQuantity);
            var cash = daPrice.ExactTimes(qMwh);
            totalUndisc = totalUndisc.Add(cash);
            var isSettled = slot.HourEndUtc <= snapshot.ValuationAt;
            if (isSettled) { settled++; realizedUndisc = realizedUndisc.Add(cash); }
            else { unsettled++; unrealizedUndisc = unrealizedUndisc.Add(cash); }
            lines.Add(new IsoVirtualHourLine(
                slot.HourStartUtc, slot.HourEndUtc, slot.OperatingDate, slot.HourBeginning, slot.Occurrence,
                slot.ClearedMw, daPrice, zeroPrice, IsoVirtualRtPriceSource.SettledActual,
                cash, zero, zero, isSettled));
            priceLines.Add(new PriceComponent(ExactQuantity.FromQuantity(qMwh), daPrice, RowPriceState.Actual, null, null, One, null));
        }

        var pv = factor is null ? totalUndisc : totalUndisc.Scale(factor.DiscountFactor);
        var realizedPv = factor is null ? realizedUndisc : realizedUndisc.Scale(factor.DiscountFactor);
        var unrealizedPv = factor is null ? unrealizedUndisc : unrealizedUndisc.Scale(factor.DiscountFactor);

        var rowVal = new ScheduleRowValue(
            Id, null, ComponentKind.Payment, null, ExactQuantity.FromQuantity(UnitQuantity),
            VolumeState.Contractual, null, [], [], priceLines.ToImmutable(),
            totalUndisc, One, Implementation, PaymentAt, factor, pv, null, null,
            ValueCoverage.UnpaidCashPresentValue, null)
        { Row = row };

        return new IsoVirtualSideValuation(
            schedule, context, [rowVal], realizedPv, unrealizedPv, settled, unsettled, lines.ToImmutable());
    }

    public bool Equals(IsoVirtualDaAwardSide? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Id == other.Id && IsoMarketKey == other.IsoMarketKey && IsoMarketCode == other.IsoMarketCode &&
             OperatingDate == other.OperatingDate && VirtualKind == other.VirtualKind &&
             SourceNodeId == other.SourceNodeId && SinkNodeId == other.SinkNodeId &&
             PaymentAt == other.PaymentAt && EnergyQuantity == other.EnergyQuantity &&
             Currency == other.Currency && Slots.SequenceEqual(other.Slots)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Id); hc.Add(IsoMarketKey); hc.Add(OperatingDate); hc.Add(VirtualKind);
        hc.Add(SourceNodeId); hc.Add(SinkNodeId); hc.Add(PaymentAt); hc.Add(Slots.Length);
        return hc.ToHashCode();
    }
}

[EconomicDefinition("iso_virtual_energy_side_v1")]
public sealed record IsoVirtualEnergySide : Side
{
    public const string Implementation = "iso_virtual_energy_side_v1";
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ConditionalWeakTable<IsoVirtualEnergySide, IsoVirtualSideSchedule> ScheduleCache = new();

    [IdentityField] public ReferenceKey IsoMarketKey { get; }
    [IdentityField] public string IsoMarketCode { get; }
    [IdentityField] public DateOnly OperatingDate { get; }
    [IdentityField] public IsoVirtualKind VirtualKind { get; }
    [IdentityField] public Guid NodeId { get; }
    [IdentityField] public IsoVirtualSettlementPolicy SettlementPolicy { get; }
    [IdentityField] public IsoVirtualRtSourcePolicy RtSourcePolicy { get; }
    [IdentityField] public IsoVirtualValuationPolicy ValuationPolicy { get; }
    [IdentityField] public DateTimeOffset PaymentAt { get; }
    [IdentityField] public ReferenceKey EnergyQuantity { get; }
    [IdentityField] public ReferenceKey Currency { get; }
    [IdentityField] public ImmutableArray<IsoVirtualHourlySlot> Slots { get; }
    [IdentityField] public IsoVirtualCurveSet Curves { get; }
    public ImmutableArray<IsoVirtualActualHour> ActualHours { get; }
    public override DefinitionIdentity? PricingBindingIdentity =>
        ActualHours.IsEmpty ? null : DefinitionIdentity.For(new IsoVirtualActualBinding(ActualHours));

    public Quantity UnitQuantity { get; }
    private readonly ImmutableDictionary<DateTimeOffset, IsoVirtualActualHour> actualByStart;
    private readonly ImmutableArray<CurveRequest> allDependencies;

    public override ImmutableArray<CurveRequest> Dependencies => allDependencies;

    public IsoVirtualEnergySide(
        Guid id,
        IsoMarketContract market,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid nodeId,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy,
        DateTimeOffset paymentAt,
        ImmutableArray<IsoVirtualHourlySlot> orderedSlots,
        IsoVirtualCurveSet curves,
        ImmutableArray<IsoVirtualActualHour> actualHours,
        SideCalendarPolicy? calendarPolicy = null)
        : base(id, calendarPolicy ?? IsoVirtualDaAwardSide.NeutralCalendars)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(curves);
        if (virtualKind is not (IsoVirtualKind.VirtualSupply or IsoVirtualKind.VirtualDemand))
            throw new MarketDataException("iso_virtual_kind", "IsoVirtualEnergySide supports virtual_supply (INC) and virtual_demand (DEC) only.");
        IsoVirtualPolicies.ValidateContractAlignment(market, virtualKind, settlementPolicy, rtSourcePolicy, valuationPolicy);
        if (nodeId == Guid.Empty)
            throw new MarketDataException("iso_virtual_node", "Single-node virtual energy side requires a non-empty pricing node.");
        if (!TradingInstant.IsSupported(paymentAt))
            throw new MarketDataException("iso_virtual_payment", "Supply an explicit supported UTC payment instant.");
        if (orderedSlots.IsDefaultOrEmpty)
            throw new MarketDataException("iso_virtual_slot", "Supply at least one validated hourly slot.");

        var actuals = actualHours.IsDefault ? ImmutableArray<IsoVirtualActualHour>.Empty : actualHours;
        var dict = ImmutableDictionary.CreateBuilder<DateTimeOffset, IsoVirtualActualHour>();
        foreach (var act in actuals)
        {
            if (act is null || act.RtNodePrice is null)
                throw new MarketDataException("iso_virtual_actual", "Energy virtual actual hours must carry an explicit node RT price.");
            IsoLmpValidator.RequireUnit(market, act.RtNodePrice.Unit);
            if (!dict.TryAdd(act.HourStartUtc, act))
                throw new MarketDataException("iso_virtual_actual", $"Duplicate RT actual hour at {act.HourStartUtc:O}.");
        }

        IsoMarketKey = new ReferenceKey(market.Reference, market.Code);
        IsoMarketCode = market.Code;
        OperatingDate = operatingDate;
        VirtualKind = virtualKind;
        NodeId = nodeId;
        SettlementPolicy = settlementPolicy;
        RtSourcePolicy = rtSourcePolicy;
        ValuationPolicy = valuationPolicy;
        PaymentAt = paymentAt;
        EnergyQuantity = market.EnergyQuantity;
        Currency = market.Currency;
        Slots = orderedSlots;
        Curves = curves;
        ActualHours = actuals.OrderBy(a => a.HourStartUtc).ToImmutableArray();
        actualByStart = dict.ToImmutable();
        UnitQuantity = new Quantity(One, EnergyQuantity);

        var deps = ImmutableArray.CreateBuilder<CurveRequest>();
        if (valuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark && curves.RtNodeCurve is { } rt)
            deps.Add(rt);
        else if (valuationPolicy == IsoVirtualValuationPolicy.ExplicitDartSpreadMark && curves.DartSpreadCurve is { } dart)
            deps.Add(dart);
        allDependencies = deps.ToImmutable();
    }

    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot)
    {
        if (snapshot is null || !TradingInstant.IsSupported(snapshot.ValuationAt))
            throw new MarketDataException("side_context", "An explicit supported valuation snapshot is required.");
        return Slots.Any(s => s.HourEndUtc > snapshot.ValuationAt) ? allDependencies : [];
    }

    public override SideSchedule GenerateSchedule() =>
        ScheduleCache.GetValue(this, static side => side.BuildSchedule());

    public override SideValuation PV(SideValuationContext context) => Evaluate(context);

    private IsoVirtualSideSchedule BuildSchedule()
    {
        var valueTerm = new ValueSideTerm(
            0, ComponentKind.Payment, Slots[0].HourStartUtc, Slots[^1].HourEndUtc, PaymentAt,
            new SidePaymentKey(Id, 0, PaymentAt, Currency), null);
        var row = new ScheduleRow(new ValueScheduleRow(Id, Currency, UnitQuantity, valueTerm, Implementation));
        return new IsoVirtualSideSchedule(Id, Currency, UnitQuantity, Implementation, [row], allDependencies, DependenciesAt, Evaluate);
    }

    private IsoVirtualSideValuation Evaluate(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("side_context", "Supply an explicit side valuation context.");

        var snapshot = context.Snapshot;
        var schedule = (IsoVirtualSideSchedule)GenerateSchedule();
        var row = schedule.Rows[0];
        var factor = PaymentDatePolicy.IsDue(PaymentAt, snapshot.ValuationAt)
            ? null
            : SidePaymentSchedule.ResolveFactors(context.Discounting, snapshot, [row.Key]).GetValueOrDefault(row.Key);

        var zero = ExactMoney.Zero(Currency);
        var totalUndisc = zero;
        var realizedUndisc = zero;
        var unrealizedUndisc = zero;
        var settled = 0;
        var unsettled = 0;
        var lines = ImmutableArray.CreateBuilder<IsoVirtualHourLine>(Slots.Length);
        var priceLines = ImmutableArray.CreateBuilder<PriceComponent>(Slots.Length);
        var expectedUnit = Slots[0].ClearedDaPrice.Unit;

        ExactUnitPrice? forwardRtPrice = null;
        ExactUnitPrice? dartSpreadPrice = null;
        var hasUnsettled = Slots.Any(s => s.HourEndUtc > snapshot.ValuationAt);
        if (hasUnsettled)
        {
            if (ValuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark)
            {
                if (Curves.RtNodeCurve is not { } req)
                    throw new MarketDataException("market_inputs_missing",
                        "Unsettled virtual energy hours require an explicit RT forward/intraday curve under intraday_rt_forward_mark_v1.");
                forwardRtPrice = context.ExactPrice(req);
                if (!forwardRtPrice.Unit.Equals(expectedUnit))
                    throw new MarketDataException("iso_virtual_curve_unit",
                        $"Forward curve '{req.Curve.Code}' price unit must match the ISO market energy price unit.");
            }
            else
            {
                if (Curves.DartSpreadCurve is not { } req)
                    throw new MarketDataException("market_inputs_missing",
                        "Unsettled virtual energy hours require an explicit DART spread curve under explicit_dart_spread_mark_v1.");
                dartSpreadPrice = context.ExactPrice(req);
                if (!dartSpreadPrice.Unit.Equals(expectedUnit))
                    throw new MarketDataException("iso_virtual_curve_unit",
                        $"DART spread curve '{req.Curve.Code}' price unit must match the ISO market energy price unit.");
            }
        }

        var isSupply = VirtualKind == IsoVirtualKind.VirtualSupply;
        foreach (var slot in Slots)
        {
            var daPrice = ExactUnitPrice.FromPrice(slot.ClearedDaPrice);
            var isSettled = slot.HourEndUtc <= snapshot.ValuationAt;
            ExactUnitPrice rtPrice;
            IsoVirtualRtPriceSource src;
            if (isSettled)
            {
                if (!actualByStart.TryGetValue(slot.HourStartUtc, out var act) || act.RtNodePrice is null)
                    throw new MarketDataException("iso_virtual_actual_missing",
                        $"Missing certified RT settlement price for settled virtual hour {slot.HourStartUtc:O}.");
                rtPrice = act.RtNodePrice;
                src = IsoVirtualRtPriceSource.SettledActual;
            }
            else if (ValuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark)
            {
                rtPrice = forwardRtPrice!;
                src = IsoVirtualRtPriceSource.IntradayForwardMark;
            }
            else
            {
                // Side-independent market convention: DART = DA - RT, hence RT = DA - DART
                rtPrice = daPrice.Subtract(dartSpreadPrice!);
                src = IsoVirtualRtPriceSource.DartSpreadMark;
            }

            var qMwh = new Quantity(slot.ClearedMw, EnergyQuantity);
            var rtCash = rtPrice.ExactTimes(qMwh);
            var daCash = daPrice.ExactTimes(qMwh);
            var dartPnl = isSupply ? daCash.Subtract(rtCash) : rtCash.Subtract(daCash);
            totalUndisc = totalUndisc.Add(rtCash);
            if (isSettled) { settled++; realizedUndisc = realizedUndisc.Add(rtCash); }
            else { unsettled++; unrealizedUndisc = unrealizedUndisc.Add(rtCash); }

            lines.Add(new IsoVirtualHourLine(
                slot.HourStartUtc, slot.HourEndUtc, slot.OperatingDate, slot.HourBeginning, slot.Occurrence,
                slot.ClearedMw, daPrice, rtPrice, src, daCash, rtCash, dartPnl, isSettled));
            priceLines.Add(new PriceComponent(ExactQuantity.FromQuantity(qMwh), rtPrice,
                isSettled ? RowPriceState.Actual : RowPriceState.Projected, null, null, One, null));
        }

        var pv = factor is null ? totalUndisc : totalUndisc.Scale(factor.DiscountFactor);
        var realizedPv = factor is null ? realizedUndisc : realizedUndisc.Scale(factor.DiscountFactor);
        var unrealizedPv = factor is null ? unrealizedUndisc : unrealizedUndisc.Scale(factor.DiscountFactor);

        var rowVal = new ScheduleRowValue(
            Id, null, ComponentKind.Payment, null, ExactQuantity.FromQuantity(UnitQuantity),
            VolumeState.Contractual, null, [], [], priceLines.ToImmutable(),
            totalUndisc, One, Implementation, PaymentAt, factor, pv, null, null,
            ValueCoverage.UnpaidCashPresentValue, null)
        { Row = row };

        return new IsoVirtualSideValuation(
            schedule, context, [rowVal], realizedPv, unrealizedPv, settled, unsettled, lines.ToImmutable());
    }

    public bool Equals(IsoVirtualEnergySide? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Id == other.Id && IsoMarketKey == other.IsoMarketKey && IsoMarketCode == other.IsoMarketCode &&
             OperatingDate == other.OperatingDate && VirtualKind == other.VirtualKind &&
             NodeId == other.NodeId && SettlementPolicy == other.SettlementPolicy &&
             RtSourcePolicy == other.RtSourcePolicy && ValuationPolicy == other.ValuationPolicy &&
             PaymentAt == other.PaymentAt && EnergyQuantity == other.EnergyQuantity &&
             Currency == other.Currency && Curves == other.Curves &&
             Slots.SequenceEqual(other.Slots) && ActualHours.SequenceEqual(other.ActualHours)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Id); hc.Add(IsoMarketKey); hc.Add(OperatingDate); hc.Add(VirtualKind);
        hc.Add(NodeId); hc.Add(SettlementPolicy); hc.Add(RtSourcePolicy); hc.Add(ValuationPolicy);
        hc.Add(PaymentAt); hc.Add(Curves); hc.Add(Slots.Length); hc.Add(ActualHours.Length);
        return hc.ToHashCode();
    }
}

[EconomicDefinition("iso_virtual_path_side_v1")]
public sealed record IsoVirtualPathSide : Side
{
    public const string Implementation = "iso_virtual_path_side_v1";
    private static readonly ExactDecimal One = ExactDecimal.Parse("1");
    private static readonly ConditionalWeakTable<IsoVirtualPathSide, IsoVirtualSideSchedule> ScheduleCache = new();

    [IdentityField] public ReferenceKey IsoMarketKey { get; }
    [IdentityField] public string IsoMarketCode { get; }
    [IdentityField] public DateOnly OperatingDate { get; }
    [IdentityField] public IsoVirtualKind VirtualKind { get; }
    [IdentityField] public Guid SourceNodeId { get; }
    [IdentityField] public Guid SinkNodeId { get; }
    [IdentityField] public int CongestionPayoffSign { get; }
    [IdentityField] public IsoVirtualSettlementPolicy SettlementPolicy { get; }
    [IdentityField] public IsoVirtualRtSourcePolicy RtSourcePolicy { get; }
    [IdentityField] public IsoVirtualValuationPolicy ValuationPolicy { get; }
    [IdentityField] public DateTimeOffset PaymentAt { get; }
    [IdentityField] public ReferenceKey EnergyQuantity { get; }
    [IdentityField] public ReferenceKey Currency { get; }
    [IdentityField] public ImmutableArray<IsoVirtualHourlySlot> Slots { get; }
    [IdentityField] public IsoVirtualCurveSet Curves { get; }
    public ImmutableArray<IsoVirtualActualHour> ActualHours { get; }
    public override DefinitionIdentity? PricingBindingIdentity =>
        ActualHours.IsEmpty ? null : DefinitionIdentity.For(new IsoVirtualActualBinding(ActualHours));

    public Quantity UnitQuantity { get; }
    private readonly ImmutableDictionary<DateTimeOffset, IsoVirtualActualHour> actualByStart;
    private readonly ImmutableArray<CurveRequest> allDependencies;

    public override ImmutableArray<CurveRequest> Dependencies => allDependencies;

    public IsoVirtualPathSide(
        Guid id,
        IsoMarketContract market,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid sourceNodeId,
        Guid sinkNodeId,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy,
        DateTimeOffset paymentAt,
        ImmutableArray<IsoVirtualHourlySlot> orderedSlots,
        IsoVirtualCurveSet curves,
        ImmutableArray<IsoVirtualActualHour> actualHours,
        SideCalendarPolicy? calendarPolicy = null)
        : base(id, calendarPolicy ?? IsoVirtualDaAwardSide.NeutralCalendars)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(curves);
        if (!IsoVirtualPolicies.IsPathKind(virtualKind))
            throw new MarketDataException("iso_virtual_kind", "IsoVirtualPathSide supports up_to_congestion (UTC) and dam_ptp_obligation only.");
        IsoVirtualPolicies.ValidateContractAlignment(market, virtualKind, settlementPolicy, rtSourcePolicy, valuationPolicy);
        if (sourceNodeId == Guid.Empty || sinkNodeId == Guid.Empty || sourceNodeId == sinkNodeId)
            throw new MarketDataException("iso_virtual_path", "Path virtual awards require distinct non-empty source and sink nodes.");
        if (!TradingInstant.IsSupported(paymentAt))
            throw new MarketDataException("iso_virtual_payment", "Supply an explicit supported UTC payment instant.");
        if (orderedSlots.IsDefaultOrEmpty)
            throw new MarketDataException("iso_virtual_slot", "Supply at least one validated hourly slot.");

        var actuals = actualHours.IsDefault ? ImmutableArray<IsoVirtualActualHour>.Empty : actualHours;
        var dict = ImmutableDictionary.CreateBuilder<DateTimeOffset, IsoVirtualActualHour>();
        foreach (var act in actuals)
        {
            if (act is null || act.RtSourcePrice is null || act.RtSinkPrice is null)
                throw new MarketDataException("iso_virtual_actual", "Path virtual actual hours must carry explicit RT source and sink prices.");
            IsoLmpValidator.RequireUnit(market, act.RtSourcePrice.Unit);
            IsoLmpValidator.RequireUnit(market, act.RtSinkPrice.Unit);
            if (act.RtSourceLossPrice is { } sl) IsoLmpValidator.RequireUnit(market, sl.Unit);
            if (act.RtSinkLossPrice is { } kl) IsoLmpValidator.RequireUnit(market, kl.Unit);
            if (!dict.TryAdd(act.HourStartUtc, act))
                throw new MarketDataException("iso_virtual_actual", $"Duplicate RT actual hour at {act.HourStartUtc:O}.");
        }

        IsoMarketKey = new ReferenceKey(market.Reference, market.Code);
        IsoMarketCode = market.Code;
        OperatingDate = operatingDate;
        VirtualKind = virtualKind;
        SourceNodeId = sourceNodeId;
        SinkNodeId = sinkNodeId;
        CongestionPayoffSign = market.CongestionPayoffSign;
        SettlementPolicy = settlementPolicy;
        RtSourcePolicy = rtSourcePolicy;
        ValuationPolicy = valuationPolicy;
        PaymentAt = paymentAt;
        EnergyQuantity = market.EnergyQuantity;
        Currency = market.Currency;
        Slots = orderedSlots;
        Curves = curves;
        ActualHours = actuals.OrderBy(a => a.HourStartUtc).ToImmutableArray();
        actualByStart = dict.ToImmutable();
        UnitQuantity = new Quantity(One, EnergyQuantity);

        var deps = ImmutableArray.CreateBuilder<CurveRequest>();
        if (valuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark)
        {
            if (curves.RtSinkCurve is { } sink) deps.Add(sink);
            if (curves.RtSourceCurve is { } src) deps.Add(src);
            if (settlementPolicy == IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss)
            {
                if (curves.RtSinkLossCurve is { } sinkLoss) deps.Add(sinkLoss);
                if (curves.RtSourceLossCurve is { } srcLoss) deps.Add(srcLoss);
            }
        }
        else if (curves.DartSpreadCurve is { } dart)
        {
            deps.Add(dart);
        }
        allDependencies = deps.ToImmutable();
    }

    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot)
    {
        if (snapshot is null || !TradingInstant.IsSupported(snapshot.ValuationAt))
            throw new MarketDataException("side_context", "An explicit supported valuation snapshot is required.");
        return Slots.Any(s => s.HourEndUtc > snapshot.ValuationAt) ? allDependencies : [];
    }

    public override SideSchedule GenerateSchedule() =>
        ScheduleCache.GetValue(this, static side => side.BuildSchedule());

    public override SideValuation PV(SideValuationContext context) => Evaluate(context);

    private IsoVirtualSideSchedule BuildSchedule()
    {
        var valueTerm = new ValueSideTerm(
            0, ComponentKind.Payment, Slots[0].HourStartUtc, Slots[^1].HourEndUtc, PaymentAt,
            new SidePaymentKey(Id, 0, PaymentAt, Currency), null);
        var row = new ScheduleRow(new ValueScheduleRow(Id, Currency, UnitQuantity, valueTerm, Implementation));
        return new IsoVirtualSideSchedule(Id, Currency, UnitQuantity, Implementation, [row], allDependencies, DependenciesAt, Evaluate);
    }

    private IsoVirtualSideValuation Evaluate(SideValuationContext context)
    {
        if (context is null)
            throw new MarketDataException("side_context", "Supply an explicit side valuation context.");

        var snapshot = context.Snapshot;
        var schedule = (IsoVirtualSideSchedule)GenerateSchedule();
        var row = schedule.Rows[0];
        var factor = PaymentDatePolicy.IsDue(PaymentAt, snapshot.ValuationAt)
            ? null
            : SidePaymentSchedule.ResolveFactors(context.Discounting, snapshot, [row.Key]).GetValueOrDefault(row.Key);

        var sign = ExactDecimal.Parse(CongestionPayoffSign.ToString(CultureInfo.InvariantCulture));
        var includeLoss = SettlementPolicy == IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss;
        var zero = ExactMoney.Zero(Currency);
        var totalUndisc = zero;
        var realizedUndisc = zero;
        var unrealizedUndisc = zero;
        var settled = 0;
        var unsettled = 0;
        var lines = ImmutableArray.CreateBuilder<IsoVirtualHourLine>(Slots.Length);
        var priceLines = ImmutableArray.CreateBuilder<PriceComponent>(Slots.Length);
        var expectedUnit = Slots[0].ClearedDaPrice.Unit;

        ExactUnitPrice RequireUnit(ExactUnitPrice price, CurveRequest req)
        {
            if (!price.Unit.Equals(expectedUnit))
                throw new MarketDataException("iso_virtual_curve_unit",
                    $"Forward curve '{req.Curve.Code}' price unit must match the ISO market energy price unit.");
            return price;
        }

        ExactUnitPrice? forwardRtSpread = null;
        ExactUnitPrice? dartSpreadMark = null;
        var hasUnsettled = Slots.Any(s => s.HourEndUtc > snapshot.ValuationAt);
        if (hasUnsettled)
        {
            if (ValuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark)
            {
                if (Curves.RtSinkCurve is not { } sinkReq || Curves.RtSourceCurve is not { } srcReq)
                    throw new MarketDataException("market_inputs_missing",
                        "Unsettled path virtual hours require explicit RT sink and RT source curves under intraday_rt_forward_mark_v1.");
                var pSink = RequireUnit(context.ExactPrice(sinkReq), sinkReq);
                var pSrc = RequireUnit(context.ExactPrice(srcReq), srcReq);
                var congSpread = pSink.Subtract(pSrc).Scale(sign);
                if (includeLoss)
                {
                    if (Curves.RtSinkLossCurve is not { } sinkLossReq || Curves.RtSourceLossCurve is not { } srcLossReq)
                        throw new MarketDataException("market_inputs_missing",
                            "PJM UTC congestion-plus-loss policy requires explicit RT sink and source marginal-loss forward curves.");
                    var pSinkL = RequireUnit(context.ExactPrice(sinkLossReq), sinkLossReq);
                    var pSrcL = RequireUnit(context.ExactPrice(srcLossReq), srcLossReq);
                    forwardRtSpread = congSpread.Add(pSinkL.Subtract(pSrcL));
                }
                else
                {
                    forwardRtSpread = congSpread;
                }
            }
            else
            {
                if (Curves.DartSpreadCurve is not { } dartReq)
                    throw new MarketDataException("market_inputs_missing",
                        "Unsettled path virtual hours require an explicit DART spread curve under explicit_dart_spread_mark_v1.");
                dartSpreadMark = RequireUnit(context.ExactPrice(dartReq), dartReq);
            }
        }

        foreach (var slot in Slots)
        {
            var daSpread = ExactUnitPrice.FromPrice(slot.ClearedDaPrice);
            var isSettled = slot.HourEndUtc <= snapshot.ValuationAt;
            ExactUnitPrice rtSpread;
            IsoVirtualRtPriceSource src;
            if (isSettled)
            {
                if (!actualByStart.TryGetValue(slot.HourStartUtc, out var act) ||
                    act.RtSourcePrice is null || act.RtSinkPrice is null)
                    throw new MarketDataException("iso_virtual_actual_missing",
                        $"Missing certified RT source/sink settlement prices for settled path virtual hour {slot.HourStartUtc:O}.");
                var congSpread = act.RtSinkPrice.Subtract(act.RtSourcePrice).Scale(sign);
                if (includeLoss)
                {
                    if (act.RtSinkLossPrice is null || act.RtSourceLossPrice is null)
                        throw new MarketDataException("iso_virtual_actual_missing",
                            $"PJM UTC congestion-plus-loss requires certified RT marginal-loss actuals for hour {slot.HourStartUtc:O}.");
                    rtSpread = congSpread.Add(act.RtSinkLossPrice.Subtract(act.RtSourceLossPrice));
                }
                else
                {
                    rtSpread = congSpread;
                }
                src = IsoVirtualRtPriceSource.SettledActual;
            }
            else if (ValuationPolicy == IsoVirtualValuationPolicy.IntradayRtForwardMark)
            {
                rtSpread = forwardRtSpread!;
                src = IsoVirtualRtPriceSource.IntradayForwardMark;
            }
            else
            {
                // Side-independent market convention: DART = DA_spread - RT_spread, hence RT_spread = DA_spread - DART
                rtSpread = daSpread.Subtract(dartSpreadMark!);
                src = IsoVirtualRtPriceSource.DartSpreadMark;
            }

            var qMwh = new Quantity(slot.ClearedMw, EnergyQuantity);
            var rtCash = rtSpread.ExactTimes(qMwh);
            var daCash = daSpread.ExactTimes(qMwh);
            var dartPnl = rtCash.Subtract(daCash);
            totalUndisc = totalUndisc.Add(rtCash);
            if (isSettled) { settled++; realizedUndisc = realizedUndisc.Add(rtCash); }
            else { unsettled++; unrealizedUndisc = unrealizedUndisc.Add(rtCash); }

            lines.Add(new IsoVirtualHourLine(
                slot.HourStartUtc, slot.HourEndUtc, slot.OperatingDate, slot.HourBeginning, slot.Occurrence,
                slot.ClearedMw, daSpread, rtSpread, src, daCash, rtCash, dartPnl, isSettled));
            priceLines.Add(new PriceComponent(ExactQuantity.FromQuantity(qMwh), rtSpread,
                isSettled ? RowPriceState.Actual : RowPriceState.Projected, null, null, One, null));
        }

        var pv = factor is null ? totalUndisc : totalUndisc.Scale(factor.DiscountFactor);
        var realizedPv = factor is null ? realizedUndisc : realizedUndisc.Scale(factor.DiscountFactor);
        var unrealizedPv = factor is null ? unrealizedUndisc : unrealizedUndisc.Scale(factor.DiscountFactor);

        var rowVal = new ScheduleRowValue(
            Id, null, ComponentKind.Payment, null, ExactQuantity.FromQuantity(UnitQuantity),
            VolumeState.Contractual, null, [], [], priceLines.ToImmutable(),
            totalUndisc, One, Implementation, PaymentAt, factor, pv, null, null,
            ValueCoverage.UnpaidCashPresentValue, null)
        { Row = row };

        return new IsoVirtualSideValuation(
            schedule, context, [rowVal], realizedPv, unrealizedPv, settled, unsettled, lines.ToImmutable());
    }

    public bool Equals(IsoVirtualPathSide? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Id == other.Id && IsoMarketKey == other.IsoMarketKey && IsoMarketCode == other.IsoMarketCode &&
             OperatingDate == other.OperatingDate && VirtualKind == other.VirtualKind &&
             SourceNodeId == other.SourceNodeId && SinkNodeId == other.SinkNodeId &&
             CongestionPayoffSign == other.CongestionPayoffSign && SettlementPolicy == other.SettlementPolicy &&
             RtSourcePolicy == other.RtSourcePolicy && ValuationPolicy == other.ValuationPolicy &&
             PaymentAt == other.PaymentAt && EnergyQuantity == other.EnergyQuantity &&
             Currency == other.Currency && Curves == other.Curves &&
             Slots.SequenceEqual(other.Slots) && ActualHours.SequenceEqual(other.ActualHours)));

    public override int GetHashCode()
    {
        var hc = new HashCode();
        hc.Add(Id); hc.Add(IsoMarketKey); hc.Add(OperatingDate); hc.Add(VirtualKind);
        hc.Add(SourceNodeId); hc.Add(SinkNodeId); hc.Add(CongestionPayoffSign);
        hc.Add(SettlementPolicy); hc.Add(RtSourcePolicy); hc.Add(ValuationPolicy);
        hc.Add(PaymentAt); hc.Add(Curves); hc.Add(Slots.Length); hc.Add(ActualHours.Length);
        return hc.ToHashCode();
    }
}
