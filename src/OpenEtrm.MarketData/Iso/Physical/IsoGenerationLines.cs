using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Physical;

// Energy is the signed quantity priced on this line. For a deviation it is
// output less the award share, both in MWh. An open deviation has no actual price.
public sealed record IsoGenerationLine(
    DeliveryInterval Interval,
    IsoGenerationFact? Award,
    ExactQuantity? AwardedEnergy,
    ExactQuantity? Energy,
    IsoGenerationPrice? Price,
    EconomicClass? Class,
    ExactMoney? Amount,
    string? Reason)
{
    public IsoGenerationFact? Instruction { get; init; }
    public IsoGenerationFact? Available { get; init; }
    public IsoGenerationFact? Reading { get; init; }
    public ExactDecimal? ExpectedOutputMw { get; init; }

    private static readonly AmountFormat Display = new(2, CashTieRule.ToEven, false, false);
    public string? DisplayAmount => Amount?.Format(Display);
}

public sealed record IsoGenerationTotal(EconomicClass Class, int Count, ExactMoney? Amount);

public sealed record IsoGenerationReport
{
    public DateOnly OperatingDay { get; }
    public DateTimeOffset ValuationAt { get; }
    public ImmutableArray<IsoGenerationLine> Lines { get; }
    public ImmutableArray<IsoGenerationTotal> Totals { get; }
    public int Gaps { get; }
    public int Unavailable { get; }

    internal IsoGenerationReport(DateOnly day, DateTimeOffset at, ImmutableArray<IsoGenerationLine> lines)
    {
        OperatingDay = day;
        ValuationAt = at;
        Lines = lines;
        Gaps = lines.Count(l => l.Reason is not null && l.Interval.End <= at);
        Unavailable = lines.Count(l => l.Reason is not null && l.Interval.End > at);
        Totals = [.. lines.Where(l => l.Class.HasValue).GroupBy(l => l.Class!.Value)
            .Select(group => new IsoGenerationTotal(group.Key, group.Count(),
                group.Any(l => l.Amount is null) ? null : group.Select(l => l.Amount!).Aggregate((a,b) => a.Add(b))))];
    }
}
