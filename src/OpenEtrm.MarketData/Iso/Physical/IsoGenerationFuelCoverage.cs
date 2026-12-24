using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static OpenEtrm.MarketData.Iso.Physical.IsoFuelKind;
using static OpenEtrm.MarketData.Iso.Physical.IsoGenerationFactKind;

namespace OpenEtrm.MarketData.Iso.Physical;

public enum IsoFuelKind { Nominated = 1, Confirmed, Scheduled, Allocated }

// One whole gas-day quantity at the resource's fuel point. A null revision withdraws it.
public sealed record IsoFuelRevision(Guid ObligationId, DateOnly GasDay, IsoFuelKind Kind, int Revision,
    DateTimeOffset EffectiveAt, DateTimeOffset KnownAt, ExactQuantity? Quantity);

// The caller binds the resource's delivery obligations and the hourly burn series at the evidence cutoff.
public sealed record IsoGenerationFuelInputs(ReferenceKey Resource, QuantityFactor HeatRate,
    ImmutableArray<IsoFuelRevision> Supply, QuantitySeries? Burn);

public sealed record IsoGenerationCommitment(DeliveryInterval Interval, IsoGenerationFact? Award,
    IsoGenerationFact? Available)
{
    public ExactDecimal? UncommittedMw => Positive(Available?.Value - Award?.Value);
    public ExactDecimal? UnavailableAwardMw => Positive(Award?.Value - Available?.Value);

    private static ExactDecimal? Positive(ExactDecimal? mw) =>
        mw is { } value && value.CompareTo(default) < 0 ? default(ExactDecimal) : mw;
}

public sealed record IsoGenerationFuelCoverage(
    ReferenceKey Resource, DateOnly GasDay, DateTimeOffset EffectiveAt, DateTimeOffset Cutoff,
    ImmutableArray<IsoGenerationCommitment> Intervals, ImmutableArray<IsoFuelRevision> SupplyHeads,
    QuantityFactor HeatRate, ExactQuantity AwardedEnergy, ExactQuantity? NominatedSupply,
    ExactQuantity ConfirmedSupply, ExactQuantity? ScheduledSupply, ExactQuantity? AllocatedSupply,
    bool CoversWholeGasDay, QuantitySeries? Burn, ExactQuantity? ActualBurn)
{
    // Positive exposure means short. A pipeline cut changes physical cover, not the confirmation.
    public ExactQuantity ImpliedFuel => ExactQuantity.FromRatio(AwardedEnergy.Scale(HeatRate.Value).Ratio,
        HeatRate.NumeratorQuantity);
    public ExactQuantity OpenFuel => Difference(ImpliedFuel, ConfirmedSupply);
    public ExactQuantity UncommittedGas => Positive(Difference(ConfirmedSupply, ImpliedFuel));
    public ExactQuantity? PipelineCut => ScheduledSupply is { } scheduled ? Difference(ConfirmedSupply, scheduled) : null;
    public ExactQuantity? FuelLimitedEnergy => ScheduledSupply is { } scheduled
        ? new(scheduled.NumeratorValue * ExactDecimal.WorkingScale,
            scheduled.DenominatorValue * HeatRate.Value.ScaledValue, HeatRate.DenominatorQuantity) : null;
    public ExactQuantity? EnergyShortfall => FuelLimitedEnergy is { } supported
        ? Positive(Difference(AwardedEnergy, supported)) : null;
    // Burn covers participating hours only. The allocation always covers the whole flow day.
    public ExactQuantity? BurnLessAllocation => CoversWholeGasDay && ActualBurn is { } burn && AllocatedSupply is { } allocated
        ? Difference(burn, allocated) : null;

    private static ExactQuantity Difference(ExactQuantity a, ExactQuantity b) =>
        a.Add(ExactQuantity.FromRatio(-b.Ratio, b.Specification));
    private static ExactQuantity Positive(ExactQuantity value) =>
        value.NumeratorValue.Sign < 0 ? new(0, 1, value.Specification) : value;

    public static IsoGenerationFuelCoverage Calculate(IsoGenerationEvidence evidence, DateOnly gasDay,
        DateTimeOffset effectiveAt, ThermalGasDay clock, IsoGenerationFuelInputs input)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(input);
        var position = evidence.Position;
        var energy = position.Market.EnergyQuantity;
        if (!TradingInstant.IsSupported(effectiveAt) || input.Resource != position.Resource ||
            input.HeatRate is not { } rate || rate.DenominatorQuantity != energy ||
            rate.NumeratorQuantity == energy || rate.NumeratorQuantity == position.Market.PowerQuantity ||
            input.Supply.IsDefault || input.Supply.Any(row => row is null))
            throw Invalid("Supply the position's resource, fuel per electrical energy unit, supply history and UTC effective time.");

        var (intervals, hours, awarded) = Commitments(evidence, gasDay, effectiveAt, clock);
        var wholeDay = position.From <= gasDay && gasDay.AddDays(1) < position.To;
        var fuel = rate.NumeratorQuantity;
        var heads = SelectSupply(input.Supply, gasDay, effectiveAt, evidence.Cutoff, fuel);
        var live = heads.Where(row => row.Quantity is not null).ToLookup(row => row.Kind);
        ExactQuantity? Sum(IsoFuelKind kind) => live.Contains(kind)
            ? live[kind].Select(row => row.Quantity!).Aggregate((a, b) => a.Add(b)) : null;

        var confirmed = live[Confirmed].ToDictionary(row => row.ObligationId, row => row.Quantity!);
        foreach (var row in live[Scheduled])
            if (!confirmed.TryGetValue(row.ObligationId, out var ceiling) || row.Quantity!.Ratio.CompareTo(ceiling.Ratio) > 0)
                throw Invalid("Each pipeline schedule needs a matching confirmation covering its quantity.");
        // A missing schedule or allocation on one purchase must not look like a cut or a burn deficit.
        var scheduled = live[Scheduled].Count() == confirmed.Count ? Sum(Scheduled) : null;
        var allocated = confirmed.Keys.Except(live[Allocated].Select(row => row.ObligationId)).Any() ? null : Sum(Allocated);
        var (meter, burn) = MeteredBurn(input.Burn, evidence, hours, effectiveAt, fuel);
        return new(position.Resource, gasDay, effectiveAt, evidence.Cutoff, intervals, heads, rate, awarded,
            Sum(Nominated), Sum(Confirmed) ?? new(0, 1, fuel), scheduled, allocated, wholeDay, meter, burn);
    }

    private static (ImmutableArray<IsoGenerationCommitment> Intervals, List<PowerInterval> Hours, ExactQuantity Awarded)
        Commitments(IsoGenerationEvidence evidence, DateOnly gasDay, DateTimeOffset effectiveAt, ThermalGasDay clock)
    {
        var position = evidence.Position;
        var energy = position.Market.EnergyQuantity;
        var intervals = ImmutableArray.CreateBuilder<IsoGenerationCommitment>();
        var hours = new List<PowerInterval>();
        var awarded = new ExactQuantity(0, 1, energy);
        // A 09:00 Central flow day overlaps at most two PJM operating dates. Clip only
        // at the participation boundary, never at a truncated evidence window.
        if (gasDay < position.From.AddDays(-1) || gasDay >= position.To)
            throw new MarketDataException("iso_generation_window", "Choose a gas day overlapping participation.");
        foreach (var day in new[] { gasDay, gasDay.AddDays(1) })
        {
            if (day < position.From || day >= position.To) continue;
            if (day < evidence.From || day >= evidence.To)
                throw new MarketDataException("iso_generation_window", $"Load generation evidence for {day:yyyy-MM-dd}.");
            var cells = position.RealTime(day);
            var i = 0;
            foreach (var hour in position.DayAhead(day))
            {
                var first = i;
                while (i < cells.Length && cells[i].Start < hour.End) i++;
                if (clock.FlowDate(hour.Delivery) != gasDay) continue;
                hours.Add(hour);
                var award = evidence.Fact(Award, hour.Start, evidence.Cutoff);
                if (award?.Value is { } mw)
                    awarded = awarded.Add(ExactQuantity.FromQuantity(new(mw, energy))
                        .ScaleFraction((hour.End - hour.Start).Ticks, TimeSpan.TicksPerHour));
                else if (cells[first].End <= effectiveAt)
                    throw new MarketDataException("iso_generation_gap",
                        $"Generation position {position.Resource.Code}, interval {hour.Start:O}: no_award.");
                for (var j = first; j < i; j++)
                    intervals.Add(new(cells[j].Delivery, award, evidence.Fact(Available, cells[j].Start, evidence.Cutoff)));
            }
        }

        return (intervals.ToImmutable(), hours, awarded);
    }

    // Select the latest visible revision per obligation and kind, including withdrawals.
    // Intraday changes replace the day's quantity. They do not create an hourly gas profile.
    private static ImmutableArray<IsoFuelRevision> SelectSupply(ImmutableArray<IsoFuelRevision> rows,
        DateOnly day, DateTimeOffset at, DateTimeOffset cutoff, ReferenceKey fuel)
    {
        var selected = new Dictionary<(Guid, IsoFuelKind), IsoFuelRevision>();
        foreach (var row in rows.Where(r => r.GasDay == day && r.EffectiveAt <= at && r.KnownAt <= cutoff)
            .OrderBy(r => r.Revision))
        {
            if (row.ObligationId == Guid.Empty || !Enum.IsDefined(row.Kind) || row.Revision < 1 ||
                !TradingInstant.IsSupported(row.EffectiveAt) || !TradingInstant.IsSupported(row.KnownAt) ||
                row.Quantity is { } q && (q.Specification != fuel || q.NumeratorValue.Sign < 0))
                throw Invalid("Supply nonnegative gas quantities with exact units and dated obligation revisions.");
            var key = (row.ObligationId, row.Kind);
            if (selected.TryGetValue(key, out var prior) && (row.Revision == prior.Revision ||
                row.KnownAt < prior.KnownAt || row.EffectiveAt < prior.EffectiveAt))
                throw Invalid("Supply distinct, chronologically ordered gas revisions per obligation, day and kind.");
            selected[key] = row;
        }
        return [..selected.Values.OrderBy(r => r.ObligationId).ThenBy(r => r.Kind)];
    }

    private static (QuantitySeries? Meter, ExactQuantity? Total) MeteredBurn(QuantitySeries? series,
        IsoGenerationEvidence evidence, List<PowerInterval> hours, DateTimeOffset at, ReferenceKey fuel)
    {
        if (series is null) return (null, null);
        var position = evidence.Position;
        if (series.Id == Guid.Empty || series.Kind != "metered_energy" || series.Quantity != fuel ||
            series.IntervalMinutes != 60 || series.Clock != position.Market.Clock ||
            series.Data is null && series.Cells.IsDefault || evidence.Facts.Any(f => f.SeriesId == series.Id))
            throw new MarketDataException("iso_generation_burn", "Supply a distinct hourly fuel meter on the market clock.");

        var readings = new Dictionary<DateTimeOffset, QuantityCell>();
        foreach (var cell in series.Values)
        {
            if (!TradingInstant.IsSupported(cell.Start) || !TradingInstant.IsSupported(cell.End) ||
                cell.End - cell.Start != TimeSpan.FromHours(1) || !PowerHours.IsCell(position.Clock, cell.Start, cell.End - cell.Start) ||
                !TradingInstant.IsSupported(cell.KnownAt) || cell.KnownAt > evidence.Cutoff || cell.Revision < 1 ||
                cell.ContextId == Guid.Empty || cell.Value.CompareTo(default) < 0 || !readings.TryAdd(cell.Start, cell))
                throw new MarketDataException("iso_generation_burn",
                    "Supply one nonnegative metered fuel reading per hour as known at the generation cutoff.");
        }
        var matched = ImmutableArray.CreateBuilder<QuantityCell>();
        var total = new ExactQuantity(0, 1, fuel);
        foreach (var hour in hours)
        {
            if (hour.End > at || !readings.TryGetValue(hour.Start, out var cell)) continue;
            matched.Add(cell);
            total = total.Add(ExactQuantity.FromQuantity(new(cell.Value, fuel)));
        }
        var meter = series with { Cells = matched.ToImmutable(), Data = null };
        return (meter, matched.Count == hours.Count ? total : null);
    }

    private static MarketDataException Invalid(string message) => new("iso_generation_fuel", message);
}
