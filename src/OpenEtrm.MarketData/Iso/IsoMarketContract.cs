using System.Collections.Immutable;
using System.Text.RegularExpressions;
using OpenEtrm.MarketData.Power;

namespace OpenEtrm.MarketData.Iso;

public enum IsoLmpStructure { EnergyCongestionLoss = 1, SingleSpp = 2 }
public enum IsoVirtualRtBasis { HourlyIntegratedRtLmp = 1, HourlyMean15mSpp = 2, HourlyMean15mFmmLmp = 3 }
public enum IsoFtrSettlementMeasure { CongestionComponent = 1, SettlementPointPrice = 2 }
public enum IsoFtrBillingStyle
{
    ProRataMonthly = 1,
    ProRataDaily = 2,
    UpfrontInvoice = 3,
    BpmInvoice = 4,
    UpfrontOrMultiYear = 5,
    UpfrontSeasonal = 6,
}
public enum IsoCapacityMarketKind
{
    Rpm = 1,
    NotApplicable = 2,
    Pra = 3,
    ResourceAdequacy = 4,
    Icap = 5,
    Fcm = 6,
    BilateralSeasonalRa = 7,
}

public sealed record IsoMarketContract
{
    public const string Implementation = "iso_market_contract_v1";
    private static readonly Regex CodePattern = new(@"^[a-z0-9][a-z0-9_.-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public ReferenceRevision Reference { get; }
    public string Code { get; }
    public string Name { get; }
    public ReferenceKey Clock { get; }
    public ReferenceKey Currency { get; }
    public ReferenceKey EnergyQuantity { get; }
    public ReferenceKey PowerQuantity { get; }
    public ReferenceKey HolidayCalendar { get; }
    public int DaSettlementMinutes { get; }
    public int RtPhysicalSettlementMinutes { get; }
    public int? RtFmmMinutes { get; }
    public IsoVirtualRtBasis RtVirtualSettlementBasis { get; }
    public IsoLmpStructure LmpStructure { get; }
    public int CongestionPayoffSign { get; }
    public IsoFtrSettlementMeasure FtrSettlementMeasure { get; }
    public bool FtrSupportsOptions { get; }
    public IsoFtrBillingStyle FtrBillingStyle { get; }
    public IsoCapacityMarketKind CapacityMarketKind { get; }
    public ExactDecimal LmpSumTolerance { get; }

    public IsoMarketContract(
        ReferenceRevision reference,
        string code,
        string name,
        ReferenceKey clock,
        ReferenceKey currency,
        ReferenceKey energyQuantity,
        ReferenceKey powerQuantity,
        ReferenceKey holidayCalendar,
        int daSettlementMinutes,
        int rtPhysicalSettlementMinutes,
        int? rtFmmMinutes,
        IsoVirtualRtBasis rtVirtualSettlementBasis,
        IsoLmpStructure lmpStructure,
        int congestionPayoffSign,
        IsoFtrSettlementMeasure ftrSettlementMeasure,
        bool ftrSupportsOptions,
        IsoFtrBillingStyle ftrBillingStyle,
        IsoCapacityMarketKind capacityMarketKind,
        ExactDecimal lmpSumTolerance)
    {
        if (reference.CatalogId == Guid.Empty || reference.RevisionId == Guid.Empty)
            throw Error("Supply an exact sealed reference revision for the ISO market contract.");
        if (string.IsNullOrWhiteSpace(code) || !CodePattern.IsMatch(code))
            throw Error("ISO market code must be 1–64 lowercase identifier characters.");
        if (string.IsNullOrWhiteSpace(name) || name.Trim() != name || name.Length > 128)
            throw Error("ISO market display name must be trimmed and 1–128 characters.");
        RequireReference(clock, reference, "clock");
        RequireReference(currency, reference, "currency");
        RequireReference(energyQuantity, reference, "energy quantity");
        RequireReference(powerQuantity, reference, "power quantity");
        RequireReference(holidayCalendar, reference, "holiday calendar");
        if (daSettlementMinutes is not (15 or 60))
            throw Error("DA settlement cadence must be 15 or 60 minutes.");
        if (rtPhysicalSettlementMinutes is not (5 or 15 or 60))
            throw Error("RT physical settlement cadence must be 5, 15, or 60 minutes.");
        if (rtFmmMinutes is not null && rtFmmMinutes is not (5 or 15))
            throw Error("RT FMM cadence, when supplied, must be 5 or 15 minutes.");
        if (!Enum.IsDefined(rtVirtualSettlementBasis) || !Enum.IsDefined(lmpStructure) ||
            !Enum.IsDefined(ftrSettlementMeasure) || !Enum.IsDefined(ftrBillingStyle) ||
            !Enum.IsDefined(capacityMarketKind))
            throw Error("Supply explicit supported ISO market enumerations.");
        if (congestionPayoffSign is not (1 or -1))
            throw Error("Congestion payoff sign must be +1 or -1.");
        if (lmpStructure == IsoLmpStructure.SingleSpp)
        {
            if (ftrSettlementMeasure != IsoFtrSettlementMeasure.SettlementPointPrice || congestionPayoffSign != 1)
                throw Error("Single-SPP markets must settle congestion rights on settlement point price with a +1 sign.");
        }
        else if (ftrSettlementMeasure != IsoFtrSettlementMeasure.CongestionComponent)
        {
            throw Error("Decomposed LMP markets must settle congestion rights on the congestion component.");
        }
        if (lmpSumTolerance.CompareTo(default) < 0 || lmpSumTolerance.CompareTo(ExactDecimal.Parse("0.05")) > 0)
            throw Error("LMP component-sum tolerance must be between 0 and 0.05.");

        Reference = reference;
        Code = code;
        Name = name;
        Clock = clock;
        Currency = currency;
        EnergyQuantity = energyQuantity;
        PowerQuantity = powerQuantity;
        HolidayCalendar = holidayCalendar;
        DaSettlementMinutes = daSettlementMinutes;
        RtPhysicalSettlementMinutes = rtPhysicalSettlementMinutes;
        RtFmmMinutes = rtFmmMinutes;
        RtVirtualSettlementBasis = rtVirtualSettlementBasis;
        LmpStructure = lmpStructure;
        CongestionPayoffSign = congestionPayoffSign;
        FtrSettlementMeasure = ftrSettlementMeasure;
        FtrSupportsOptions = ftrSupportsOptions;
        FtrBillingStyle = ftrBillingStyle;
        CapacityMarketKind = capacityMarketKind;
        LmpSumTolerance = lmpSumTolerance;
    }

    public PowerInterval[] CompileDayAheadIntervals(DateOnly from, DateOnly to, PowerClock clock, TimeOfUse mask, DateOnly[] holidays) =>
        PowerHours.Compile(from, to, clock, mask, holidays, DaSettlementMinutes);

    public PowerInterval[] CompileRealTimePhysicalIntervals(DateOnly from, DateOnly to, PowerClock clock, DateOnly[] holidays) =>
        PowerHours.Compile(from, to, clock, TimeOfUse.All(RtPhysicalSettlementMinutes), holidays, RtPhysicalSettlementMinutes);

    public int CountEligibleTouHours(DateOnly from, DateOnly to, PowerClock clock, TimeOfUse mask, DateOnly[] holidays)
    {
        if (DaSettlementMinutes != 60)
            throw Error("Eligible TOU hour counts require a 60-minute day-ahead interval contract.");
        if (to <= from)
            throw Error("Supply an ordered delivery window whose end date follows its start date.");
        ArgumentNullException.ThrowIfNull(holidays);
        var count = 0;
        var cursor = from;
        while (cursor < to)
        {
            var chunkEnd = cursor.AddDays(365) < to ? cursor.AddDays(365) : to;
            var chunkHolidays = holidays.Length == 0
                ? holidays
                : holidays.Where(d => d >= cursor && d < chunkEnd).ToArray();
            count += PowerHours.Compile(cursor, chunkEnd, clock, mask, chunkHolidays, 60).Length;
            cursor = chunkEnd;
        }
        return count;
    }

    public static TimeOfUse BuildTouMask(string touSelection, int minutes, int peakStartHour, int peakEndHour, bool peakSaturday) =>
        touSelection switch
        {
            "all_hours" => TimeOfUse.All(minutes),
            "on_peak" => TimeOfUse.WeekdayBlock(minutes, peakStartHour, peakEndHour, peakSaturday),
            "off_peak" => TimeOfUse.WeekdayBlock(minutes, peakStartHour, peakEndHour, peakSaturday).Complement(),
            "weekend_on_peak" => SubtractMask(
                TimeOfUse.DailyBlock(minutes, peakStartHour, peakEndHour),
                TimeOfUse.WeekdayBlock(minutes, peakStartHour, peakEndHour, peakSaturday)),
            "night_off_peak" => TimeOfUse.DailyBlock(minutes, peakStartHour, peakEndHour).Complement(),
            _ => throw Error("Choose a supported ISO time-of-use selection (All hours, On-peak, Off-peak, Weekend on-peak, or Night off-peak).")
        };

    private static TimeOfUse SubtractMask(TimeOfUse superset, TimeOfUse subset)
    {
        static string Diff(string a, string b) => new(a.Zip(b, (x, y) => x == '1' && y == '0' ? '1' : '0').ToArray());
        return new TimeOfUse(superset.Minutes, Diff(superset.NonHolidays, subset.NonHolidays), Diff(superset.Holidays, subset.Holidays));
    }

    private static void RequireReference(ReferenceKey key, ReferenceRevision revision, string label)
    {
        if (key.Revision != revision || string.IsNullOrWhiteSpace(key.Code))
            throw Error($"ISO market {label} must reference the contract's exact sealed reference revision.");
    }

    public static IsoLmpStructure ParseLmpStructure(string? value) => value switch
    {
        "energy_congestion_loss" => IsoLmpStructure.EnergyCongestionLoss,
        "single_spp" => IsoLmpStructure.SingleSpp,
        _ => throw Error("Choose a supported LMP structure (decomposed Energy + Congestion + Loss or Single SPP).")
    };

    public static string Wire(IsoLmpStructure value) => value switch
    {
        IsoLmpStructure.EnergyCongestionLoss => "energy_congestion_loss",
        IsoLmpStructure.SingleSpp => "single_spp",
        _ => throw Error("Unsupported LMP structure.")
    };

    public static IsoVirtualRtBasis ParseVirtualRtBasis(string? value) => value switch
    {
        "hourly_integrated_rt_lmp" => IsoVirtualRtBasis.HourlyIntegratedRtLmp,
        "hourly_mean_15m_spp" => IsoVirtualRtBasis.HourlyMean15mSpp,
        "hourly_mean_15m_fmm_lmp" => IsoVirtualRtBasis.HourlyMean15mFmmLmp,
        _ => throw Error("Choose a supported virtual RT settlement basis.")
    };

    public static string Wire(IsoVirtualRtBasis value) => value switch
    {
        IsoVirtualRtBasis.HourlyIntegratedRtLmp => "hourly_integrated_rt_lmp",
        IsoVirtualRtBasis.HourlyMean15mSpp => "hourly_mean_15m_spp",
        IsoVirtualRtBasis.HourlyMean15mFmmLmp => "hourly_mean_15m_fmm_lmp",
        _ => throw Error("Unsupported virtual RT settlement basis.")
    };

    public static IsoFtrSettlementMeasure ParseFtrSettlementMeasure(string? value) => value switch
    {
        "congestion_component" => IsoFtrSettlementMeasure.CongestionComponent,
        "settlement_point_price" => IsoFtrSettlementMeasure.SettlementPointPrice,
        _ => throw Error("Choose a supported FTR settlement measure.")
    };

    public static string Wire(IsoFtrSettlementMeasure value) => value switch
    {
        IsoFtrSettlementMeasure.CongestionComponent => "congestion_component",
        IsoFtrSettlementMeasure.SettlementPointPrice => "settlement_point_price",
        _ => throw Error("Unsupported FTR settlement measure.")
    };

    public static IsoFtrBillingStyle ParseFtrBillingStyle(string? value) => value switch
    {
        "pro_rata_monthly" => IsoFtrBillingStyle.ProRataMonthly,
        "pro_rata_daily" => IsoFtrBillingStyle.ProRataDaily,
        "upfront_invoice" => IsoFtrBillingStyle.UpfrontInvoice,
        "bpm_invoice" => IsoFtrBillingStyle.BpmInvoice,
        "upfront_or_multi_year" => IsoFtrBillingStyle.UpfrontOrMultiYear,
        "upfront_seasonal" => IsoFtrBillingStyle.UpfrontSeasonal,
        _ => throw Error("Choose a supported FTR billing style.")
    };

    public static string Wire(IsoFtrBillingStyle value) => value switch
    {
        IsoFtrBillingStyle.ProRataMonthly => "pro_rata_monthly",
        IsoFtrBillingStyle.ProRataDaily => "pro_rata_daily",
        IsoFtrBillingStyle.UpfrontInvoice => "upfront_invoice",
        IsoFtrBillingStyle.BpmInvoice => "bpm_invoice",
        IsoFtrBillingStyle.UpfrontOrMultiYear => "upfront_or_multi_year",
        IsoFtrBillingStyle.UpfrontSeasonal => "upfront_seasonal",
        _ => throw Error("Unsupported FTR billing style.")
    };

    public static IsoCapacityMarketKind ParseCapacityMarketKind(string? value) => value switch
    {
        "rpm" => IsoCapacityMarketKind.Rpm,
        "not_applicable" => IsoCapacityMarketKind.NotApplicable,
        "pra" => IsoCapacityMarketKind.Pra,
        "resource_adequacy" => IsoCapacityMarketKind.ResourceAdequacy,
        "icap" => IsoCapacityMarketKind.Icap,
        "fcm" => IsoCapacityMarketKind.Fcm,
        "bilateral_seasonal_ra" => IsoCapacityMarketKind.BilateralSeasonalRa,
        _ => throw Error("Choose a supported capacity market kind.")
    };

    public static string Wire(IsoCapacityMarketKind value) => value switch
    {
        IsoCapacityMarketKind.Rpm => "rpm",
        IsoCapacityMarketKind.NotApplicable => "not_applicable",
        IsoCapacityMarketKind.Pra => "pra",
        IsoCapacityMarketKind.ResourceAdequacy => "resource_adequacy",
        IsoCapacityMarketKind.Icap => "icap",
        IsoCapacityMarketKind.Fcm => "fcm",
        IsoCapacityMarketKind.BilateralSeasonalRa => "bilateral_seasonal_ra",
        _ => throw Error("Unsupported capacity market kind.")
    };

    private static MarketDataException Error(string message) => new("iso_market_contract", message);
}
