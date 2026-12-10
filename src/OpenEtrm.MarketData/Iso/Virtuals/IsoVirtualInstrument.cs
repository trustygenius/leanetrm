using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Virtuals;

public sealed record IsoVirtualValuationBreakdown(
    ExactMoney DaClearedCash,
    ExactMoney RtFloatingValue,
    ExactMoney RealizedDartPnl,
    ExactMoney UnrealizedDartPnl,
    ExactMoney NetDartPnl,
    int SettledHours,
    int UnsettledHours,
    int TotalHours,
    ExactDecimal TotalClearedMwh,
    ImmutableArray<IsoVirtualHourLine> Hours,
    InstrumentValuation Valuation);

public sealed record IsoVirtualDeterminationReceipt(
    Guid InstrumentId,
    string IsoMarketCode,
    DateOnly OperatingDate,
    IsoVirtualKind VirtualKind,
    IsoVirtualSettlementPolicy SettlementPolicy,
    IsoVirtualRtSourcePolicy RtSourcePolicy,
    ExactMoney DaClearedCash,
    ExactMoney RtSettledCash,
    ExactMoney RealizedDartPnl,
    ExactMoney UnrealizedDartPnl,
    ExactMoney NetDartPnl,
    int SettledHours,
    int UnsettledHours,
    int TotalHours,
    ExactDecimal TotalClearedMwh,
    DateTimeOffset DeterminedAtUtc,
    string InputSha256);

[EconomicDefinition("iso_virtual_v1")]
public sealed record IsoVirtualInstrument : SidedInstrument
{
    public const string ModelVersion = "iso_virtual_pv_v1";
    private static readonly ExactDecimal PlusOne = ExactDecimal.Parse("1");
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");

    [IdentityField] public ReferenceKey IsoMarketKey { get; }
    [IdentityField] public string IsoMarketCode { get; }
    [IdentityField] public DateOnly OperatingDate { get; }
    [IdentityField] public IsoVirtualKind VirtualKind { get; }
    [IdentityField] public Guid SourceNodeId { get; }
    [IdentityField] public Guid? SinkNodeId { get; }
    [IdentityField] public IsoVirtualSettlementPolicy SettlementPolicy { get; }
    [IdentityField] public IsoVirtualRtSourcePolicy RtSourcePolicy { get; }
    [IdentityField] public IsoVirtualValuationPolicy ValuationPolicy { get; }
    [IdentityField] public DateTimeOffset PaymentAt { get; }

    public IsoVirtualDaAwardSide DaAwardSide { get; }
    public Side RtFloatingSide { get; }

    public override ReferenceKey Currency => DaAwardSide.Currency;
    public override Quantity UnitQuantity => DaAwardSide.UnitQuantity;
    public override bool SupportsQuantityScaling => true;
    internal override bool SupportsSettlement => false;

    public ImmutableArray<IsoVirtualHourlySlot> Slots => DaAwardSide.Slots;

    public ExactDecimal TotalClearedMwh
    {
        get
        {
            var sum = ExactDecimal.Parse("0");
            foreach (var s in DaAwardSide.Slots) sum += s.ClearedMw;
            return sum;
        }
    }

    private IsoVirtualInstrument(
        Guid id,
        ImmutableArray<SideMembership> sides,
        ReferenceKey isoMarketKey,
        string isoMarketCode,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid sourceNodeId,
        Guid? sinkNodeId,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy,
        DateTimeOffset paymentAt,
        IsoVirtualDaAwardSide daAwardSide,
        Side rtFloatingSide)
        : base(id, sides)
    {
        IsoMarketKey = isoMarketKey;
        IsoMarketCode = isoMarketCode;
        OperatingDate = operatingDate;
        VirtualKind = virtualKind;
        SourceNodeId = sourceNodeId;
        SinkNodeId = sinkNodeId;
        SettlementPolicy = settlementPolicy;
        RtSourcePolicy = rtSourcePolicy;
        ValuationPolicy = valuationPolicy;
        PaymentAt = paymentAt;
        DaAwardSide = daAwardSide;
        RtFloatingSide = rtFloatingSide;
    }

    public static IsoVirtualInstrument CreateEnergy(
        Guid id,
        IsoMarketContract market,
        PowerClock clock,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid nodeId,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy,
        DateTimeOffset paymentAt,
        ImmutableArray<IsoVirtualHourlySlot> slots,
        IsoVirtualCurveSet curves,
        ImmutableArray<IsoVirtualActualHour> actualHours,
        Guid? daSideId = null,
        Guid? rtSideId = null)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(clock);
        if (virtualKind is not (IsoVirtualKind.VirtualSupply or IsoVirtualKind.VirtualDemand))
            throw new MarketDataException("iso_virtual_kind", "CreateEnergy supports virtual_supply (INC) and virtual_demand (DEC) only.");
        IsoVirtualPolicies.ValidateContractAlignment(market, virtualKind, settlementPolicy, rtSourcePolicy, valuationPolicy);
        var ordered = IsoVirtualPolicies.ValidateAndOrderSlots(market, clock, operatingDate, slots, isPath: false, settlementPolicy);

        var resolvedDaId = daSideId is { } d && d != Guid.Empty ? d : DeterministicSideId(id, "da_award");
        var resolvedRtId = rtSideId is { } r && r != Guid.Empty ? r : DeterministicSideId(id, "rt_energy");
        var daSide = new IsoVirtualDaAwardSide(resolvedDaId, market, operatingDate, virtualKind, nodeId, null, paymentAt, ordered);
        var rtSide = new IsoVirtualEnergySide(resolvedRtId, market, operatingDate, virtualKind, nodeId,
            settlementPolicy, rtSourcePolicy, valuationPolicy, paymentAt, ordered, curves, actualHours);

        var daCoeff = virtualKind == IsoVirtualKind.VirtualSupply ? PlusOne : MinusOne;
        var rtCoeff = virtualKind == IsoVirtualKind.VirtualSupply ? MinusOne : PlusOne;
        ImmutableArray<SideMembership> sides =
        [
            new SideMembership(daSide, daCoeff),
            new SideMembership(rtSide, rtCoeff)
        ];

        return new IsoVirtualInstrument(
            id, sides, new ReferenceKey(market.Reference, market.Code), market.Code,
            operatingDate, virtualKind, nodeId, null,
            settlementPolicy, rtSourcePolicy, valuationPolicy, paymentAt, daSide, rtSide);
    }

    public static IsoVirtualInstrument CreatePath(
        Guid id,
        IsoMarketContract market,
        PowerClock clock,
        DateOnly operatingDate,
        IsoVirtualKind virtualKind,
        Guid sourceNodeId,
        Guid sinkNodeId,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy,
        DateTimeOffset paymentAt,
        ImmutableArray<IsoVirtualHourlySlot> slots,
        IsoVirtualCurveSet curves,
        ImmutableArray<IsoVirtualActualHour> actualHours,
        Guid? daSideId = null,
        Guid? rtSideId = null)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(clock);
        if (!IsoVirtualPolicies.IsPathKind(virtualKind))
            throw new MarketDataException("iso_virtual_kind", "CreatePath supports up_to_congestion (UTC) and dam_ptp_obligation only.");
        IsoVirtualPolicies.ValidateContractAlignment(market, virtualKind, settlementPolicy, rtSourcePolicy, valuationPolicy);
        var ordered = IsoVirtualPolicies.ValidateAndOrderSlots(market, clock, operatingDate, slots, isPath: true, settlementPolicy);

        var resolvedDaId = daSideId is { } d && d != Guid.Empty ? d : DeterministicSideId(id, "da_award");
        var resolvedRtId = rtSideId is { } r && r != Guid.Empty ? r : DeterministicSideId(id, "rt_path");
        var daSide = new IsoVirtualDaAwardSide(resolvedDaId, market, operatingDate, virtualKind, sourceNodeId, sinkNodeId, paymentAt, ordered);
        var rtSide = new IsoVirtualPathSide(resolvedRtId, market, operatingDate, virtualKind, sourceNodeId, sinkNodeId,
            settlementPolicy, rtSourcePolicy, valuationPolicy, paymentAt, ordered, curves, actualHours);

        ImmutableArray<SideMembership> sides =
        [
            new SideMembership(daSide, MinusOne),
            new SideMembership(rtSide, PlusOne)
        ];

        return new IsoVirtualInstrument(
            id, sides, new ReferenceKey(market.Reference, market.Code), market.Code,
            operatingDate, virtualKind, sourceNodeId, sinkNodeId,
            settlementPolicy, rtSourcePolicy, valuationPolicy, paymentAt, daSide, rtSide);
    }

    public IsoVirtualValuationBreakdown EvaluateConnectedBreakdown(
        ConnectedValuation valuation,
        ImmutableDictionary<CurveRequest, CurvePointKey> bindings,
        CurveBuild? authority,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(valuation);
        var env = valuation.Market(bindings, authority, ct);
        var dependencies = Sides.SelectMany(m => m.Side.DependenciesAt(valuation.Snapshot)).Distinct().ToImmutableArray();
        var discounting = new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted);
        var sideCtx = env.Context(discounting, dependencies, ct);
        return EvaluateBreakdown(sideCtx);
    }

    public IsoVirtualValuationBreakdown EvaluateBreakdown(SideValuationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var val = PV(context);
        var daVal = (IsoVirtualSideValuation)val.Sides[0].Value;
        var rtVal = (IsoVirtualSideValuation)val.Sides[1].Value;

        var daCoeff = Sides[0].Coefficient;
        var rtCoeff = Sides[1].Coefficient;

        var daClearedCash = daVal.PresentValue.Scale(daCoeff);
        var rtFloatingValue = rtVal.PresentValue.Scale(rtCoeff);
        var realizedDart = daVal.RealizedCash.Scale(daCoeff).Add(rtVal.RealizedCash.Scale(rtCoeff));
        var unrealizedDart = daVal.UnrealizedCash.Scale(daCoeff).Add(rtVal.UnrealizedCash.Scale(rtCoeff));
        var netDart = val.PresentValue;

        // Sign each hourly DA/RT cashflow with the instrument's Side coefficients so vertical sums match totals and DaCash + RtCash == DartPnl
        var signedHours = rtVal.HourLines.Select(h => new IsoVirtualHourLine(
            h.HourStartUtc, h.HourEndUtc, h.OperatingDate, h.HourBeginning, h.Occurrence,
            h.ClearedMw, h.ClearedDaPrice, h.RtPrice, h.RtPriceSource,
            h.DaCash.Scale(daCoeff), h.RtCash.Scale(rtCoeff), h.DartPnl, h.IsSettled)).ToImmutableArray();

        return new IsoVirtualValuationBreakdown(
            daClearedCash,
            rtFloatingValue,
            realizedDart,
            unrealizedDart,
            netDart,
            rtVal.SettledHours,
            rtVal.UnsettledHours,
            Slots.Length,
            TotalClearedMwh,
            signedHours,
            val);
    }

    private static Guid DeterministicSideId(Guid instrumentId, string role)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"iso_virtual_side_v1|{instrumentId:D}|{role}"));
        Span<byte> bytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}

public static class IsoVirtualSettlementCalculator
{
    public static IsoVirtualDeterminationReceipt BuildDetermination(
        IsoVirtualInstrument instrument,
        IsoVirtualValuationBreakdown breakdown,
        DateTimeOffset determinedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(breakdown);
        if (!TradingInstant.IsSupported(determinedAtUtc))
            throw new MarketDataException("iso_virtual_determination", "Supply an explicit supported UTC determination instant.");

        var rtCoeff = instrument.Sides[1].Coefficient;
        var rtVal = (IsoVirtualSideValuation)breakdown.Valuation.Sides[1].Value;
        var rtSettledCash = rtVal.RealizedCash.Scale(rtCoeff);
        var sb = new StringBuilder();
        sb.Append("iso_virtual_det_v1|")
          .Append(instrument.IsoMarketCode).Append('|')
          .Append(instrument.OperatingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('|')
          .Append(IsoVirtualPolicies.Wire(instrument.VirtualKind)).Append('|')
          .Append(IsoVirtualPolicies.Wire(instrument.SettlementPolicy)).Append('|')
          .Append(IsoVirtualPolicies.Wire(instrument.RtSourcePolicy)).Append('|')
          .Append(instrument.SourceNodeId.ToString("D")).Append('|')
          .Append(instrument.SinkNodeId?.ToString("D") ?? "-");

        foreach (var h in breakdown.Hours)
        {
            sb.Append('\n')
              .Append(h.HourStartUtc.ToString("O", CultureInfo.InvariantCulture)).Append('|')
              .Append(h.ClearedMw).Append('|')
              .Append(h.ClearedDaPrice.NumeratorValue).Append('/').Append(h.ClearedDaPrice.DenominatorValue).Append('|')
              .Append(h.RtPrice.NumeratorValue).Append('/').Append(h.RtPrice.DenominatorValue).Append('|')
              .Append(h.IsSettled ? "S" : "U");
        }

        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        return new IsoVirtualDeterminationReceipt(
            instrument.Id,
            instrument.IsoMarketCode,
            instrument.OperatingDate,
            instrument.VirtualKind,
            instrument.SettlementPolicy,
            instrument.RtSourcePolicy,
            breakdown.DaClearedCash,
            rtSettledCash,
            breakdown.RealizedDartPnl,
            breakdown.UnrealizedDartPnl,
            breakdown.NetDartPnl,
            breakdown.SettledHours,
            breakdown.UnsettledHours,
            breakdown.TotalHours,
            breakdown.TotalClearedMwh,
            determinedAtUtc,
            sha);
    }
}
