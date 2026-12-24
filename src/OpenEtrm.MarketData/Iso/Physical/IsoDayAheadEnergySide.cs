using OpenEtrm.MarketData.Iso.Ftr;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Physical;

[EconomicDefinition("iso_day_ahead_energy_side_v1")]
public sealed record IsoDayAheadEnergySide : IsoGenerationSide
{
    [IdentityField] public IsoFtrActualRuleTerm ActualRule { get; }

    public IsoDayAheadEnergySide(Guid id, IsoGenerationTerms position, IsoGenerationEvidence evidence,
        IsoFtrActualRuleTerm actualRule) : base(id, position, evidence)
    {
        ArgumentNullException.ThrowIfNull(actualRule);
        ActualRule = actualRule;
    }

    private protected override IEnumerable<IsoGenerationLine> Lines(DateOnly day, DateTimeOffset at, DateTimeOffset cutoff)
    {
        var rule = ActualRule.ToIntervalActualRule(Position.Clock);
        foreach (var hour in Position.DayAhead(day))
        {
            var interval = hour.Delivery;
            var ended = interval.End <= at;
            var award = Evidence.Fact(IsoGenerationFactKind.Award, interval.Start, cutoff);
            var price = Evidence.Price(IsoSeriesRole.DaHourlyLmp, interval.Start);
            if (award?.Value is not {} mw)
            {
                if (ended) yield return new(interval, award, null, null, price, null, null, "no_award");
                continue;
            }

            var energy = Energy(mw, interval);
            if (price is null || !rule.Eligible(price.Actual, interval, at))
                yield return new(interval, award, energy, energy, price, null, null, "day_ahead_price");
            else
                yield return new(interval, award, energy, energy, price, ended ? EconomicClass.Realised : EconomicClass.Unrealised,
                    energy.Times(price.Total), null);
        }
    }
}
