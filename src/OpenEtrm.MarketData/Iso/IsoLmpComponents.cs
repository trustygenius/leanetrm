using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso;

public enum IsoPriceMeasure
{
    TotalLmp = 1,
    EnergyComponent = 2,
    CongestionComponent = 3,
    MarginalLossComponent = 4,
    SettlementPointPrice = 5,
    AncillaryClearingPrice = 6,
}

public enum IsoSeriesRole
{
    DaHourlyLmp = 1,
    RtPhysicalIntervalLmp = 2,
    RtVirtualHourlyLmp = 3,
    RtFmmLmp = 4,
}

public sealed record IsoIntervalComponentPrice
{
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }
    public IsoPriceMeasure Measure { get; }
    public UnitPrice Price { get; }
    public int? ProviderRevision { get; }

    public IsoIntervalComponentPrice(DateTimeOffset start, DateTimeOffset end, IsoPriceMeasure measure, UnitPrice price, int? providerRevision)
    {
        if (!TradingInstant.IsSupported(start) || !TradingInstant.IsSupported(end) || end <= start)
            throw new MarketDataException("iso_lmp_interval", "Supply ordered exact UTC interval boundaries.");
        if (!Enum.IsDefined(measure) || price is null)
            throw new MarketDataException("iso_lmp_interval", "Supply an explicit price measure and unit price.");
        if (providerRevision is not null && providerRevision < 1)
            throw new MarketDataException("iso_lmp_interval", "Provider revision must be positive when supplied.");
        Start = start;
        End = end;
        Measure = measure;
        Price = price;
        ProviderRevision = providerRevision;
    }
}

public sealed record IsoLmpIntervalComponents(
    DateTimeOffset Start,
    DateTimeOffset End,
    UnitPrice? TotalLmp,
    UnitPrice? EnergyComponent,
    UnitPrice? CongestionComponent,
    UnitPrice? MarginalLossComponent,
    UnitPrice? SettlementPointPrice,
    int? ProviderRevision);

public sealed record IsoHourlyMeanPrice(
    DateTimeOffset HourStart,
    DateTimeOffset HourEnd,
    DateOnly OperatingDate,
    int HourBeginning,
    int Occurrence,
    ExactUnitPrice MeanPrice,
    int ConstituentCount);

public static class IsoLmpValidator
{
    public static IsoPriceMeasure ParseMeasure(string? value) => value switch
    {
        "total_lmp" => IsoPriceMeasure.TotalLmp,
        "energy_component" => IsoPriceMeasure.EnergyComponent,
        "congestion_component" => IsoPriceMeasure.CongestionComponent,
        "loss_component" => IsoPriceMeasure.MarginalLossComponent,
        "settlement_point_price" => IsoPriceMeasure.SettlementPointPrice,
        "ancillary_clearing_price" => IsoPriceMeasure.AncillaryClearingPrice,
        _ => throw new MarketDataException("iso_lmp_measure", "Choose a supported ISO interval price measure.")
    };

    public static string Wire(IsoPriceMeasure measure) => measure switch
    {
        IsoPriceMeasure.TotalLmp => "total_lmp",
        IsoPriceMeasure.EnergyComponent => "energy_component",
        IsoPriceMeasure.CongestionComponent => "congestion_component",
        IsoPriceMeasure.MarginalLossComponent => "loss_component",
        IsoPriceMeasure.SettlementPointPrice => "settlement_point_price",
        IsoPriceMeasure.AncillaryClearingPrice => "ancillary_clearing_price",
        _ => throw new MarketDataException("iso_lmp_measure", "Unsupported ISO interval price measure.")
    };

    public static IsoSeriesRole ParseSeriesRole(string? value) => value switch
    {
        "da_hourly_lmp" => IsoSeriesRole.DaHourlyLmp,
        "rt_physical_interval_lmp" => IsoSeriesRole.RtPhysicalIntervalLmp,
        "rt_virtual_hourly_lmp" => IsoSeriesRole.RtVirtualHourlyLmp,
        "rt_fmm_lmp" => IsoSeriesRole.RtFmmLmp,
        _ => throw new MarketDataException("iso_series_role", "Choose a supported ISO series role.")
    };

    public static string Wire(IsoSeriesRole role) => role switch
    {
        IsoSeriesRole.DaHourlyLmp => "da_hourly_lmp",
        IsoSeriesRole.RtPhysicalIntervalLmp => "rt_physical_interval_lmp",
        IsoSeriesRole.RtVirtualHourlyLmp => "rt_virtual_hourly_lmp",
        IsoSeriesRole.RtFmmLmp => "rt_fmm_lmp",
        _ => throw new MarketDataException("iso_series_role", "Unsupported ISO series role.")
    };

    public static void ValidateInterval(IsoMarketContract market, IsoLmpIntervalComponents row, int? expectedIntervalMinutes = null)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(row);
        if (!TradingInstant.IsSupported(row.Start) || !TradingInstant.IsSupported(row.End) || row.End <= row.Start)
            throw new MarketDataException("iso_lmp_interval", "Supply ordered exact UTC interval boundaries.");
        var span = row.End - row.Start;
        if (row.Start.Second != 0 || row.Start.Ticks % TimeSpan.TicksPerMinute != 0 ||
            span.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new MarketDataException("iso_lmp_interval", "Interval boundaries must align to whole minutes with zero seconds.");
        if (expectedIntervalMinutes is int expected)
        {
            if (span != TimeSpan.FromMinutes(expected) || (row.Start.Minute % expected) != 0)
                throw new MarketDataException("iso_lmp_interval", $"Interval must align to exact {expected}-minute clock boundaries.");
        }

        if (market.LmpStructure == IsoLmpStructure.SingleSpp)
        {
            if (row.SettlementPointPrice is null ||
                row.TotalLmp is not null || row.EnergyComponent is not null ||
                row.CongestionComponent is not null || row.MarginalLossComponent is not null)
                throw new MarketDataException("iso_lmp_structure_mismatch",
                    "Single-SPP markets accept only settlement point prices and refuse decomposed LMP components.");
            RequireUnit(market, row.SettlementPointPrice.Unit);
            return;
        }

        if (row.SettlementPointPrice is not null)
            throw new MarketDataException("iso_lmp_structure_mismatch",
                "Decomposed LMP markets do not accept single settlement point price rows.");
        if (row.TotalLmp is null || row.EnergyComponent is null || row.CongestionComponent is null || row.MarginalLossComponent is null)
            throw new MarketDataException("iso_lmp_component_missing",
                "Decomposed LMP capture requires total, energy, congestion, and marginal loss components.");

        var unit = row.TotalLmp.Unit;
        RequireUnit(market, unit);
        if (row.EnergyComponent.Unit != unit || row.CongestionComponent.Unit != unit || row.MarginalLossComponent.Unit != unit)
            throw new MarketDataException("iso_lmp_unit_mismatch", "All LMP components in an interval must share the exact price unit.");

        var expectedTotal = market.CongestionPayoffSign == 1
            ? row.EnergyComponent.Value + row.CongestionComponent.Value + row.MarginalLossComponent.Value
            : row.EnergyComponent.Value - row.CongestionComponent.Value + row.MarginalLossComponent.Value;
        var diff = row.TotalLmp.Value - expectedTotal;
        if (diff.CompareTo(default) < 0) diff = -diff;
        if (diff.CompareTo(market.LmpSumTolerance) > 0)
            throw new MarketDataException("iso_lmp_component_mismatch",
                $"LMP component sum mismatch at {row.Start:O}: total {row.TotalLmp.Value} differs from formula {expectedTotal} by {diff} (tolerance {market.LmpSumTolerance}).");
    }

    internal static void RequireUnit(IsoMarketContract market, PriceUnit unit)
    {
        if (unit.Currency != market.Currency || unit.Quantity != market.EnergyQuantity || unit.Multiplier != ExactDecimal.Parse("1"))
            throw new MarketDataException("iso_lmp_unit_mismatch", "LMP price unit must match the ISO market's exact currency, energy unit, and unit multiplier of 1.");
    }
}

public static class IsoLmpEvaluator
{
    public static ExactUnitPrice ComputeSignedPathSpread(IsoMarketContract market, IsoLmpIntervalComponents source, IsoLmpIntervalComponents sink)
    {
        IsoLmpValidator.ValidateInterval(market, source);
        IsoLmpValidator.ValidateInterval(market, sink);
        if (source.Start != sink.Start || source.End != sink.End)
            throw new MarketDataException("iso_lmp_alignment", "Path spread calculation requires aligned source and sink intervals.");

        var (srcPrice, sinkPrice) = market.FtrSettlementMeasure switch
        {
            IsoFtrSettlementMeasure.CongestionComponent => (source.CongestionComponent!, sink.CongestionComponent!),
            IsoFtrSettlementMeasure.SettlementPointPrice => (source.SettlementPointPrice!, sink.SettlementPointPrice!),
            _ => throw new MarketDataException("iso_market_contract", "Unsupported congestion-right settlement measure.")
        };

        var diff = ExactUnitPrice.FromPrice(sinkPrice).Subtract(ExactUnitPrice.FromPrice(srcPrice));
        return market.CongestionPayoffSign == 1 ? diff : diff.Scale(ExactDecimal.Parse("-1"));
    }

    // Aggregates native 5-minute or 15-minute RT prices into exact whole local hours using duration weights.
    // Valid strictly for flat-MW hourly obligations/virtuals; varying subhourly physical schedules must use EvaluatePairedIntervals.
    public static ImmutableArray<IsoHourlyMeanPrice> AggregateSubhourlyToHourlyMean(
        IsoMarketContract market,
        IReadOnlyList<IsoIntervalComponentPrice> subhourly,
        PowerClock clock,
        int? expectedMinutesOverride = null)
    {
        ArgumentNullException.ThrowIfNull(market);
        ArgumentNullException.ThrowIfNull(subhourly);
        ArgumentNullException.ThrowIfNull(clock);
        if (subhourly.Count == 0)
            throw new MarketDataException("iso_lmp_incomplete_hour", "Supply at least one complete native hour of subhourly intervals.");

        var expectedMinutes = expectedMinutesOverride ?? market.RtPhysicalSettlementMinutes;
        if (expectedMinutes is not (5 or 15))
            throw new MarketDataException("iso_lmp_cadence", "Subhourly-to-hourly aggregation applies only to 5-minute or 15-minute real-time cadences.");

        var expectedSpan = TimeSpan.FromMinutes(expectedMinutes);
        var measure = subhourly[0].Measure;
        var unit = subhourly[0].Price.Unit;
        IsoLmpValidator.RequireUnit(market, unit);

        var ordered = subhourly.OrderBy(r => r.Start).ToArray();
        var seenStarts = new HashSet<DateTimeOffset>();
        var dayHours = new Dictionary<DateOnly, PowerInterval[]>();
        var grouped = new Dictionary<(DateOnly Day, int HourBeginning, int Occurrence, DateTimeOffset HourStart, DateTimeOffset HourEnd), List<IsoIntervalComponentPrice>>();

        PowerInterval ResolveHour(DateTimeOffset instant)
        {
            var local = clock.LocalAt(instant);
            var day = DateOnly.FromDateTime(local.DateTime);
            if (!dayHours.TryGetValue(day, out var hours))
                dayHours[day] = hours = PowerHours.Compile(day, day.AddDays(1), clock, TimeOfUse.All(60), [], 60);
            foreach (var hour in hours)
            {
                if (instant >= hour.Start && instant < hour.End)
                    return hour;
            }
            throw new MarketDataException("iso_lmp_interval", "Subhourly interval does not fall inside a valid operating hour for the market clock.");
        }

        foreach (var row in ordered)
        {
            if (row.Measure != measure || row.Price.Unit != unit)
                throw new MarketDataException("iso_lmp_unit_mismatch", "Aggregated subhourly intervals must share one measure and price unit.");
            if (row.Start.Second != 0 || row.Start.Ticks % TimeSpan.TicksPerMinute != 0 ||
                (row.Start.Minute % expectedMinutes) != 0 || row.End - row.Start != expectedSpan)
                throw new MarketDataException("iso_lmp_interval", $"Subhourly intervals must align to exact {expectedMinutes}-minute clock boundaries.");
            if (!seenStarts.Add(row.Start))
                throw new MarketDataException("iso_lmp_incomplete_hour", "Subhourly intervals must be distinct and match the ISO's native real-time cadence.");
            var hour = ResolveHour(row.Start);
            if (row.End > hour.End)
                throw new MarketDataException("iso_lmp_interval", "Subhourly interval crosses a local operating hour boundary.");
            var hourKey = (hour.OperatingDate, hour.HourBeginning, hour.Occurrence, hour.Start, hour.End);
            if (!grouped.TryGetValue(hourKey, out var list)) grouped[hourKey] = list = [];
            list.Add(row);
        }

        var expectedCount = 60 / expectedMinutes;
        var results = ImmutableArray.CreateBuilder<IsoHourlyMeanPrice>(grouped.Count);
        foreach (var ((day, hb, occ, hourStart, hourEnd), list) in grouped.OrderBy(kv => kv.Key.HourStart))
        {
            if (list.Count != expectedCount || list[0].Start != hourStart || list[^1].End != hourEnd)
                throw new MarketDataException("iso_lmp_incomplete_hour",
                    $"Incomplete subhourly coverage for {day:yyyy-MM-dd} hour beginning {hb:D2} (occurrence {occ}): expected {expectedCount} aligned intervals, got {list.Count}.");
            for (var i = 1; i < list.Count; i++)
            {
                if (list[i].Start != list[i - 1].End)
                    throw new MarketDataException("iso_lmp_incomplete_hour", "Subhourly intervals within an hour must be contiguous.");
            }
            var exactPrices = list.Select(r => ExactUnitPrice.FromPrice(r.Price)).ToArray();
            var (num, den) = DurationWeights.Mean([..list.Select((r, i) => (r.End - r.Start, exactPrices[i].NumeratorValue, exactPrices[i].DenominatorValue))]);
            results.Add(new IsoHourlyMeanPrice(hourStart, hourEnd, day, hb, occ,
                ExactUnitPrice.FromFraction(num, den, unit), list.Count));
        }

        return results.ToImmutable();
    }

    // Evaluates paired subhourly (e.g., 5-minute PJM or 15-minute ERCOT) quantities in MW against matching interval prices.
    public static ExactMoney EvaluatePairedIntervals(IReadOnlyList<IsoIntervalComponentPrice> prices, IReadOnlyList<ExactDecimal> mwQuantities)
    {
        if (prices is null || mwQuantities is null || prices.Count == 0 || prices.Count != mwQuantities.Count)
            throw new MarketDataException("iso_lmp_alignment", "Supply matching non-empty interval price and MW quantity sequences.");
        var unit = prices[0].Price.Unit;
        var total = ExactMoney.Zero(unit.Currency);
        for (var i = 0; i < prices.Count; i++)
        {
            var row = prices[i];
            if (row.Price.Unit != unit)
                throw new MarketDataException("iso_lmp_unit_mismatch", "All paired intervals must share one price unit.");
            var minutes = (row.End - row.Start).Ticks / TimeSpan.TicksPerMinute;
            if ((row.End - row.Start).Ticks % TimeSpan.TicksPerMinute != 0 || minutes <= 0)
                throw new MarketDataException("iso_lmp_interval", "Interval duration must be a positive whole number of minutes.");
            // MWh = MW * (minutes / 60); Cash = Price * MWh
            var pricePerMwh = ExactUnitPrice.FromPrice(row.Price);
            var scaled = pricePerMwh.ScaleFraction(minutes, 60);
            var cash = scaled.ExactTimes(new Quantity(mwQuantities[i], unit.Quantity));
            total = total.Add(cash);
        }
        return total;
    }

    public static (ExactUnitPrice Mean, ExactUnitPrice Min, ExactUnitPrice Max) SummarizeSpreads(
        IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End, ExactUnitPrice Spread)> points,
        PriceUnit unit)
    {
        if (points is null || points.Count == 0)
            throw new MarketDataException("iso_lmp_alignment", "Supply at least one aligned spread interval to summarize.");
        var (num, den) = DurationWeights.Mean([..points.Select(p => (p.End - p.Start, p.Spread.NumeratorValue, p.Spread.DenominatorValue))]);
        var mean = ExactUnitPrice.FromFraction(num, den, unit);
        var min = points[0].Spread;
        var max = points[0].Spread;
        for (var i = 1; i < points.Count; i++)
        {
            var cur = points[i].Spread;
            if ((cur.NumeratorValue * min.DenominatorValue) < (min.NumeratorValue * cur.DenominatorValue)) min = cur;
            if ((cur.NumeratorValue * max.DenominatorValue) > (max.NumeratorValue * cur.DenominatorValue)) max = cur;
        }
        return (mean, min, max);
    }
}
