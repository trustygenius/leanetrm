using System.Collections.Immutable;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static OpenEtrm.MarketData.Iso.Physical.IsoGenerationFactKind;

namespace OpenEtrm.MarketData.Iso.Physical;

[EconomicDefinition("iso_real_time_deviation_side_v1")]
public sealed record IsoRealTimeDeviationSide : IsoGenerationSide
{
    [IdentityField] public IsoDeviationTerms Deviation { get; }

    public IsoRealTimeDeviationSide(Guid id, IsoGenerationTerms position, IsoGenerationEvidence evidence,
        IsoDeviationTerms deviation) : base(id, position, evidence)
    {
        ArgumentNullException.ThrowIfNull(deviation);
        deviation.Validate();
        if (evidence.Curve != deviation.Mark)
            throw new MarketDataException("iso_generation_curve", "The dated contracts must belong to the position's real-time mark.");
        Deviation = deviation;
    }

    private protected override IEnumerable<IsoGenerationLine> Lines(DateOnly day, DateTimeOffset at, DateTimeOffset cutoff)
    {
        // Join by UTC span. The two copies of a repeated local hour can have different awards.
        var hours = Position.DayAhead(day);
        var hour = 0;
        foreach (var cell in Position.RealTime(day))
        {
            if (cell.Start >= hours[hour].End) hour++;
            var award = Evidence.Fact(Award, hours[hour].Start, cutoff);
            if (cell.End > at && award?.Value is null) continue;
            yield return Line(cell.Delivery, award, at, cutoff);
        }
    }

    private IsoGenerationLine Line(DeliveryInterval interval, IsoGenerationFact? award, DateTimeOffset at, DateTimeOffset cutoff)
    {
        var ended = interval.End <= at;
        var instruction = Evidence.Fact(Instruction, interval.Start, cutoff);
        var available = Evidence.Fact(Available, interval.Start, cutoff);
        var reading = ended ? Evidence.Fact(Meter, interval.Start, cutoff) : null;
        var price = ended ? Evidence.Price(IsoSeriesRole.RtPhysicalIntervalLmp, interval.Start) : null;
        ExactQuantity? share = null;
        ExactDecimal? expected = null;

        IsoGenerationLine Result(string? reason, EconomicClass? classification = null, ExactQuantity? deviation = null) =>
            new(interval, award, share, deviation, price, classification, deviation?.Times(price!.Total), reason)
            {
                Instruction = instruction, Available = available, Reading = reading, ExpectedOutputMw = expected
            };

        if (award?.Value is not {} mw) return Result("no_award");
        share = Energy(mw, interval);
        var output = instruction?.Value ?? mw;
        expected = available?.Value is {} cap && cap.CompareTo(output) < 0 ? cap : output;

        if (!ended)
            return new(interval, award, share, Energy(expected.Value - mw, interval), null, EconomicClass.Unrealised, null, null)
            {
                Instruction = instruction, Available = available, ExpectedOutputMw = expected
            };

        // A missing price has priority even if a reading is also missing or invalid.
        if (price is null) return Result("real_time_price");
        if (reading?.Value is {} mwh)
        {
            if (mwh.CompareTo(default) < 0 && Deviation.MeterRange == "net_output_nonnegative_v1")
                return Result("reading_out_of_range");
            var actual = ExactQuantity.FromQuantity(new(mwh, Position.Market.EnergyQuantity));
            return Result(null, EconomicClass.Realised, actual.Add(share.Scale(-One)));
        }
        if (Deviation.PendingRule == "gap_until_actual_v1") return Result("reading_missing");
        if (at >= interval.End.AddMinutes(Deviation.Deadline.OffsetMinutes)) return Result("reading_overdue");
        return Result(null, EconomicClass.Estimated, Energy(expected.Value - mw, interval));
    }

    public override ImmutableArray<CurveRequest> DependenciesAt(MarketSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (Deviation.Mark is not {} curve) return [];
        var cutoff = snapshot.Knowledge?.KnownAt ?? snapshot.MarketCutoff;
        var at = snapshot.ValuationAt;
        // Restrict the scan to days with an open award visible at this cutoff.
        var days = Evidence.Facts.Where(f => f.Kind == Award && f.Value.HasValue && f.KnownAt <= cutoff && f.End > at)
            .Select(f => Position.Clock.OperatingDate(f.Start)).Distinct();
        var requests = ImmutableArray.CreateBuilder<CurveRequest>();
        foreach (var day in days)
        {
            if (day < Position.From || day >= Position.To) continue;
            if (Lines(day, at, cutoff).Any(l => l.Class == EconomicClass.Unrealised && !l.Energy!.NumeratorValue.IsZero))
                requests.Add(Contract(curve, day));
        }
        return [..requests.Distinct()];
    }

    private CurveRequest Contract(CurveKey curve, DateOnly day) =>
        DatedContract.ForDay(curve, Evidence.Contracts, day, message => new MarketDataException("iso_generation_curve", message));

    private protected override ExactUnitPrice OpenPrice(IsoGenerationLine line, SideValuationContext context)
    {
        if (Deviation.Mark is not {} curve) throw Gap(line, "no_real_time_mark");
        var price = context.ExactPrice(Contract(curve, line.Interval.OperatingDate));
        IsoLmpValidator.RequireUnit(Position.Market, price.Unit);
        return price;
    }
}
