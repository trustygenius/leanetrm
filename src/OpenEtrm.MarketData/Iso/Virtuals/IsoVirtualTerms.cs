using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Virtuals;

public enum IsoVirtualKind
{
    VirtualSupply = 1,
    VirtualDemand = 2,
    UpToCongestion = 3,
    DamPtpObligation = 4,
}

public enum IsoVirtualSettlementPolicy
{
    EnergyDaRtSpread = 1,
    PjmUtcCongestionOnly = 2,
    PjmUtcCongestionPlusLoss = 3,
    ErcotDamPtpSpp = 4,
}

public enum IsoVirtualRtSourcePolicy
{
    HourlyIntegratedRtLmp = 1,
    HourlyMean15mSpp = 2,
    HourlyMean15mFmmLmp = 3,
}

public enum IsoVirtualValuationPolicy
{
    IntradayRtForwardMark = 1,
    ExplicitDartSpreadMark = 2,
}

public enum IsoVirtualRtPriceSource
{
    SettledActual = 1,
    IntradayForwardMark = 2,
    DartSpreadMark = 3,
}

public static class IsoVirtualPolicies
{
    public static IsoVirtualKind ParseKind(string? value) => value?.Trim() switch
    {
        "virtual_supply" => IsoVirtualKind.VirtualSupply,
        "virtual_demand" => IsoVirtualKind.VirtualDemand,
        "up_to_congestion" => IsoVirtualKind.UpToCongestion,
        "dam_ptp_obligation" => IsoVirtualKind.DamPtpObligation,
        _ => throw new MarketDataException("iso_virtual_kind",
            "Choose a supported ISO virtual kind (virtual_supply, virtual_demand, up_to_congestion, or dam_ptp_obligation).")
    };

    public static string Wire(IsoVirtualKind kind) => kind switch
    {
        IsoVirtualKind.VirtualSupply => "virtual_supply",
        IsoVirtualKind.VirtualDemand => "virtual_demand",
        IsoVirtualKind.UpToCongestion => "up_to_congestion",
        IsoVirtualKind.DamPtpObligation => "dam_ptp_obligation",
        _ => throw new MarketDataException("iso_virtual_kind", "Unsupported ISO virtual kind.")
    };

    public static IsoVirtualSettlementPolicy ParseSettlementPolicy(string? value) => value?.Trim() switch
    {
        "energy_da_rt_spread_v1" => IsoVirtualSettlementPolicy.EnergyDaRtSpread,
        "pjm_utc_congestion_only_v1" => IsoVirtualSettlementPolicy.PjmUtcCongestionOnly,
        "pjm_utc_congestion_plus_loss_v1" => IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss,
        "ercot_dam_ptp_spp_v1" => IsoVirtualSettlementPolicy.ErcotDamPtpSpp,
        _ => throw new MarketDataException("iso_virtual_policy_mismatch",
            "Choose a supported ISO virtual settlement policy.")
    };

    public static string Wire(IsoVirtualSettlementPolicy policy) => policy switch
    {
        IsoVirtualSettlementPolicy.EnergyDaRtSpread => "energy_da_rt_spread_v1",
        IsoVirtualSettlementPolicy.PjmUtcCongestionOnly => "pjm_utc_congestion_only_v1",
        IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss => "pjm_utc_congestion_plus_loss_v1",
        IsoVirtualSettlementPolicy.ErcotDamPtpSpp => "ercot_dam_ptp_spp_v1",
        _ => throw new MarketDataException("iso_virtual_policy_mismatch", "Unsupported ISO virtual settlement policy.")
    };

    public static IsoVirtualRtSourcePolicy ParseRtSourcePolicy(string? value) => value?.Trim() switch
    {
        "hourly_integrated_rt_lmp_v1" => IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
        "hourly_mean_15m_spp_v1" => IsoVirtualRtSourcePolicy.HourlyMean15mSpp,
        "hourly_mean_15m_fmm_lmp_v1" => IsoVirtualRtSourcePolicy.HourlyMean15mFmmLmp,
        _ => throw new MarketDataException("iso_virtual_rt_basis_mismatch",
            "Choose a supported ISO virtual real-time source policy.")
    };

    public static string Wire(IsoVirtualRtSourcePolicy policy) => policy switch
    {
        IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp => "hourly_integrated_rt_lmp_v1",
        IsoVirtualRtSourcePolicy.HourlyMean15mSpp => "hourly_mean_15m_spp_v1",
        IsoVirtualRtSourcePolicy.HourlyMean15mFmmLmp => "hourly_mean_15m_fmm_lmp_v1",
        _ => throw new MarketDataException("iso_virtual_rt_basis_mismatch", "Unsupported ISO virtual RT source policy.")
    };

    public static IsoVirtualValuationPolicy ParseValuationPolicy(string? value) => value?.Trim() switch
    {
        "intraday_rt_forward_mark_v1" => IsoVirtualValuationPolicy.IntradayRtForwardMark,
        "explicit_dart_spread_mark_v1" => IsoVirtualValuationPolicy.ExplicitDartSpreadMark,
        _ => throw new MarketDataException("iso_virtual_valuation_policy",
            "Choose a supported ISO virtual valuation policy (intraday_rt_forward_mark_v1 or explicit_dart_spread_mark_v1).")
    };

    public static string Wire(IsoVirtualValuationPolicy policy) => policy switch
    {
        IsoVirtualValuationPolicy.IntradayRtForwardMark => "intraday_rt_forward_mark_v1",
        IsoVirtualValuationPolicy.ExplicitDartSpreadMark => "explicit_dart_spread_mark_v1",
        _ => throw new MarketDataException("iso_virtual_valuation_policy", "Unsupported ISO virtual valuation policy.")
    };

    public static IsoVirtualRtSourcePolicy ExpectedRtSourcePolicy(IsoMarketContract market) =>
        market.RtVirtualSettlementBasis switch
        {
            IsoVirtualRtBasis.HourlyIntegratedRtLmp => IsoVirtualRtSourcePolicy.HourlyIntegratedRtLmp,
            IsoVirtualRtBasis.HourlyMean15mSpp => IsoVirtualRtSourcePolicy.HourlyMean15mSpp,
            IsoVirtualRtBasis.HourlyMean15mFmmLmp => IsoVirtualRtSourcePolicy.HourlyMean15mFmmLmp,
            _ => throw new MarketDataException("iso_virtual_rt_basis_mismatch", "Unsupported ISO market virtual RT settlement basis.")
        };

    public static bool IsPathKind(IsoVirtualKind kind) =>
        kind is IsoVirtualKind.UpToCongestion or IsoVirtualKind.DamPtpObligation;

    public static void ValidateContractAlignment(
        IsoMarketContract market,
        IsoVirtualKind kind,
        IsoVirtualSettlementPolicy settlementPolicy,
        IsoVirtualRtSourcePolicy rtSourcePolicy,
        IsoVirtualValuationPolicy valuationPolicy)
    {
        ArgumentNullException.ThrowIfNull(market);
        if (!Enum.IsDefined(kind))
            throw new MarketDataException("iso_virtual_kind", "Choose an explicit supported ISO virtual kind.");
        if (!Enum.IsDefined(settlementPolicy))
            throw new MarketDataException("iso_virtual_policy_mismatch", "Choose an explicit supported ISO virtual settlement policy.");
        if (!Enum.IsDefined(rtSourcePolicy))
            throw new MarketDataException("iso_virtual_rt_basis_mismatch", "Choose an explicit supported ISO virtual RT source policy.");
        if (!Enum.IsDefined(valuationPolicy))
            throw new MarketDataException("iso_virtual_valuation_policy", "Choose an explicit supported ISO virtual valuation policy.");

        var expectedRt = ExpectedRtSourcePolicy(market);
        if (rtSourcePolicy != expectedRt)
            throw new MarketDataException("iso_virtual_rt_basis_mismatch",
                $"ISO market '{market.Code}' requires virtual RT source policy '{Wire(expectedRt)}', not '{Wire(rtSourcePolicy)}'.");

        switch (kind)
        {
            case IsoVirtualKind.VirtualSupply:
            case IsoVirtualKind.VirtualDemand:
                if (settlementPolicy != IsoVirtualSettlementPolicy.EnergyDaRtSpread)
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        "Single-node virtual supply/demand awards must use settlement policy 'energy_da_rt_spread_v1'.");
                break;

            case IsoVirtualKind.UpToCongestion:
                if (!string.Equals(market.Code, "pjm", StringComparison.Ordinal))
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        "Up-to-Congestion (UTC) and its settlement policies are supported only for PJM.");
                if (market.LmpStructure != IsoLmpStructure.EnergyCongestionLoss)
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        $"Up-to-Congestion (UTC) requires a decomposed Energy+Congestion+Loss LMP market; '{market.Code}' uses Single SPP.");
                if (settlementPolicy is not (IsoVirtualSettlementPolicy.PjmUtcCongestionOnly or IsoVirtualSettlementPolicy.PjmUtcCongestionPlusLoss))
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        "Up-to-Congestion (UTC) requires 'pjm_utc_congestion_only_v1' or 'pjm_utc_congestion_plus_loss_v1'.");
                break;

            case IsoVirtualKind.DamPtpObligation:
                if (market.LmpStructure != IsoLmpStructure.SingleSpp)
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        $"DAM PTP Obligation requires a Single-SPP market (ERCOT); '{market.Code}' uses decomposed LMPs.");
                if (settlementPolicy != IsoVirtualSettlementPolicy.ErcotDamPtpSpp)
                    throw new MarketDataException("iso_virtual_policy_mismatch",
                        "ERCOT DAM PTP Obligation requires settlement policy 'ercot_dam_ptp_spp_v1'.");
                break;
        }
    }

    public static ImmutableArray<IsoVirtualHourlySlot> ValidateAndOrderSlots(
        IsoMarketContract market,
        PowerClock clock,
        DateOnly operatingDate,
        ImmutableArray<IsoVirtualHourlySlot> slots,
        bool isPath,
        IsoVirtualSettlementPolicy? settlementPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(clock);
        if (operatingDate.Year < 2000 || operatingDate.Year > 2100)
            throw new MarketDataException("iso_virtual_date", "Operating date must lie between 2000-01-01 and 2100-12-31.");
        if (slots.IsDefaultOrEmpty)
            throw new MarketDataException("iso_virtual_slot", "Supply at least one hourly cleared virtual slot for the operating day.");

        var nativeHours = market.CompileDayAheadIntervals(operatingDate, operatingDate.AddDays(1), clock, TimeOfUse.All(60), []);
        var byStart = nativeHours.ToDictionary(h => h.Start);
        var seen = new HashSet<DateTimeOffset>();
        var ordered = slots.OrderBy(s => s.HourStartUtc).ToImmutableArray();
        var sign = ExactDecimal.Parse(market.CongestionPayoffSign.ToString(CultureInfo.InvariantCulture));

        foreach (var slot in ordered)
        {
            if (slot is null)
                throw new MarketDataException("iso_virtual_slot", "Hourly virtual slots cannot be null.");
            if (!byStart.TryGetValue(slot.HourStartUtc, out var native) ||
                slot.HourEndUtc != native.End ||
                slot.OperatingDate != operatingDate ||
                slot.HourBeginning != native.HourBeginning ||
                slot.Occurrence != native.Occurrence)
                throw new MarketDataException("iso_virtual_slot",
                    $"Virtual slot {slot.HourStartUtc:O} (HB {slot.HourBeginning:D2} occ {slot.Occurrence}) does not match an exact native operating hour of {operatingDate:yyyy-MM-dd} under '{market.Clock.Code}'.");
            if (!seen.Add(slot.HourStartUtc))
                throw new MarketDataException("iso_virtual_slot",
                    $"Duplicate hourly virtual slot at {slot.HourStartUtc:O}.");
            IsoLmpValidator.RequireUnit(market, slot.ClearedDaPrice.Unit);
            if (slot.ClearedDaSourcePrice is { } sp) IsoLmpValidator.RequireUnit(market, sp.Unit);
            if (slot.ClearedDaSinkPrice is { } kp) IsoLmpValidator.RequireUnit(market, kp.Unit);
            if (!isPath && (slot.ClearedDaSourcePrice is not null || slot.ClearedDaSinkPrice is not null))
                throw new MarketDataException("iso_virtual_slot",
                    "Single-node virtual supply/demand slots must not carry separate path source/sink cleared DA prices.");
            if (isPath && slot.ClearedDaSourcePrice is { } srcP && slot.ClearedDaSinkPrice is { } sinkP &&
                settlementPolicy is IsoVirtualSettlementPolicy.PjmUtcCongestionOnly or IsoVirtualSettlementPolicy.ErcotDamPtpSpp)
            {
                var expectedSpread = (sinkP.Value - srcP.Value) * sign;
                if (expectedSpread != slot.ClearedDaPrice.Value)
                    throw new MarketDataException("iso_virtual_slot",
                        $"Path cleared DA spread ({slot.ClearedDaPrice.Value}) does not match signed sink minus source ({expectedSpread}) at {slot.HourStartUtc:O}.");
            }
        }

        return ordered;
    }
}

[EconomicDefinition("iso_virtual_hourly_slot_v1")]
public sealed record IsoVirtualHourlySlot
{
    private static readonly ExactDecimal Zero = ExactDecimal.Parse("0");

    [IdentityField] public DateTimeOffset HourStartUtc { get; }
    [IdentityField] public DateTimeOffset HourEndUtc { get; }
    [IdentityField] public DateOnly OperatingDate { get; }
    [IdentityField] public int HourBeginning { get; }
    [IdentityField] public int Occurrence { get; }
    [IdentityField] public ExactDecimal ClearedMw { get; }
    [IdentityField] public UnitPrice ClearedDaPrice { get; }
    [IdentityField] public UnitPrice? ClearedDaSourcePrice { get; }
    [IdentityField] public UnitPrice? ClearedDaSinkPrice { get; }

    public IsoVirtualHourlySlot(
        DateTimeOffset hourStartUtc,
        DateTimeOffset hourEndUtc,
        DateOnly operatingDate,
        int hourBeginning,
        int occurrence,
        ExactDecimal clearedMw,
        UnitPrice clearedDaPrice,
        UnitPrice? clearedDaSourcePrice = null,
        UnitPrice? clearedDaSinkPrice = null)
    {
        if (!TradingInstant.IsSupported(hourStartUtc) || !TradingInstant.IsSupported(hourEndUtc) ||
            hourEndUtc - hourStartUtc != TimeSpan.FromHours(1) ||
            hourStartUtc.Minute != 0 || hourStartUtc.Second != 0 || hourStartUtc.Ticks % TimeSpan.TicksPerHour != 0)
            throw new MarketDataException("iso_virtual_slot", "Virtual hourly slot boundaries must align to one exact UTC hour.");
        if (hourBeginning is < 0 or > 23)
            throw new MarketDataException("iso_virtual_slot", "Hour beginning must be between 0 and 23.");
        if (occurrence is not (1 or 2))
            throw new MarketDataException("iso_virtual_slot", "DST hour occurrence must be 1 or 2.");
        if (clearedMw.CompareTo(Zero) <= 0)
            throw new MarketDataException("iso_virtual_slot", "Cleared virtual MW must be strictly positive.");
        if (clearedDaPrice is null)
            throw new MarketDataException("iso_virtual_slot", "Supply an explicit cleared day-ahead price for each virtual hourly slot.");
        if ((clearedDaSourcePrice is null) != (clearedDaSinkPrice is null))
            throw new MarketDataException("iso_virtual_slot", "Supply both cleared DA source and sink prices together, or omit both.");

        HourStartUtc = hourStartUtc;
        HourEndUtc = hourEndUtc;
        OperatingDate = operatingDate;
        HourBeginning = hourBeginning;
        Occurrence = occurrence;
        ClearedMw = clearedMw;
        ClearedDaPrice = clearedDaPrice;
        ClearedDaSourcePrice = clearedDaSourcePrice;
        ClearedDaSinkPrice = clearedDaSinkPrice;
    }
}

[EconomicDefinition("iso_virtual_curve_set_v1")]
public sealed record IsoVirtualCurveSet
{
    public static readonly IsoVirtualCurveSet None = new(null, null, null, null, null, null);

    [IdentityField] public CurveRequest? RtNodeCurve { get; }
    [IdentityField] public CurveRequest? RtSinkCurve { get; }
    [IdentityField] public CurveRequest? RtSourceCurve { get; }
    [IdentityField] public CurveRequest? RtSinkLossCurve { get; }
    [IdentityField] public CurveRequest? RtSourceLossCurve { get; }
    [IdentityField] public CurveRequest? DartSpreadCurve { get; }

    public IsoVirtualCurveSet(
        CurveRequest? rtNodeCurve,
        CurveRequest? rtSinkCurve,
        CurveRequest? rtSourceCurve,
        CurveRequest? rtSinkLossCurve,
        CurveRequest? rtSourceLossCurve,
        CurveRequest? dartSpreadCurve)
    {
        RtNodeCurve = rtNodeCurve;
        RtSinkCurve = rtSinkCurve;
        RtSourceCurve = rtSourceCurve;
        RtSinkLossCurve = rtSinkLossCurve;
        RtSourceLossCurve = rtSourceLossCurve;
        DartSpreadCurve = dartSpreadCurve;
    }

    public static IsoVirtualCurveSet ForNode(CurveRequest rtNodeCurve) =>
        new(rtNodeCurve, null, null, null, null, null);

    public static IsoVirtualCurveSet ForPath(CurveRequest rtSinkCurve, CurveRequest rtSourceCurve) =>
        new(null, rtSinkCurve, rtSourceCurve, null, null, null);

    public static IsoVirtualCurveSet ForPathWithLoss(
        CurveRequest rtSinkCurve,
        CurveRequest rtSourceCurve,
        CurveRequest rtSinkLossCurve,
        CurveRequest rtSourceLossCurve) =>
        new(null, rtSinkCurve, rtSourceCurve, rtSinkLossCurve, rtSourceLossCurve, null);

    public static IsoVirtualCurveSet ForDartSpread(CurveRequest dartSpreadCurve) =>
        new(null, null, null, null, null, dartSpreadCurve);
}

[EconomicDefinition("iso_virtual_actual_hour_v1")]
public sealed record IsoVirtualActualHour
{
    [IdentityField] public DateTimeOffset HourStartUtc { get; }
    [IdentityField] public DateTimeOffset HourEndUtc { get; }
    [IdentityField] public ExactUnitPrice? RtNodePrice { get; }
    [IdentityField] public ExactUnitPrice? RtSourcePrice { get; }
    [IdentityField] public ExactUnitPrice? RtSinkPrice { get; }
    [IdentityField] public ExactUnitPrice? RtSourceLossPrice { get; }
    [IdentityField] public ExactUnitPrice? RtSinkLossPrice { get; }

    private IsoVirtualActualHour(
        DateTimeOffset hourStartUtc,
        DateTimeOffset hourEndUtc,
        ExactUnitPrice? rtNodePrice,
        ExactUnitPrice? rtSourcePrice,
        ExactUnitPrice? rtSinkPrice,
        ExactUnitPrice? rtSourceLossPrice,
        ExactUnitPrice? rtSinkLossPrice)
    {
        if (!TradingInstant.IsSupported(hourStartUtc) || !TradingInstant.IsSupported(hourEndUtc) ||
            hourEndUtc - hourStartUtc != TimeSpan.FromHours(1))
            throw new MarketDataException("iso_virtual_actual", "Virtual real-time actual boundaries must span one exact UTC hour.");
        HourStartUtc = hourStartUtc;
        HourEndUtc = hourEndUtc;
        RtNodePrice = rtNodePrice;
        RtSourcePrice = rtSourcePrice;
        RtSinkPrice = rtSinkPrice;
        RtSourceLossPrice = rtSourceLossPrice;
        RtSinkLossPrice = rtSinkLossPrice;
    }

    public static IsoVirtualActualHour ForEnergy(DateTimeOffset start, DateTimeOffset end, ExactUnitPrice rtNodePrice)
    {
        ArgumentNullException.ThrowIfNull(rtNodePrice);
        return new(start, end, rtNodePrice, null, null, null, null);
    }

    public static IsoVirtualActualHour ForPath(
        DateTimeOffset start,
        DateTimeOffset end,
        ExactUnitPrice rtSourcePrice,
        ExactUnitPrice rtSinkPrice,
        ExactUnitPrice? rtSourceLossPrice = null,
        ExactUnitPrice? rtSinkLossPrice = null)
    {
        ArgumentNullException.ThrowIfNull(rtSourcePrice);
        ArgumentNullException.ThrowIfNull(rtSinkPrice);
        if ((rtSourceLossPrice is null) != (rtSinkLossPrice is null))
            throw new MarketDataException("iso_virtual_actual", "Supply both source and sink marginal-loss actuals together, or omit both.");
        return new(start, end, null, rtSourcePrice, rtSinkPrice, rtSourceLossPrice, rtSinkLossPrice);
    }
}

[EconomicDefinition("iso_virtual_actual_binding_v1")]
public sealed record IsoVirtualActualBinding(
    [property: IdentityField] ImmutableArray<IsoVirtualActualHour> ActualHours);
