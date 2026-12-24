using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Iso.Physical;

public enum IsoGenerationFactKind { Award = 1, Instruction, Available, Meter }

// The three power series are in MW. A meter value is MWh over its native interval.
// A null value is an explicit withdrawal with its own revision.
[EconomicDefinition("iso_generation_fact_v1")]
public sealed record IsoGenerationFact(
    [property: IdentityField] IsoGenerationFactKind Kind,
    [property: IdentityField] DateTimeOffset Start,
    [property: IdentityField] DateTimeOffset End,
    [property: IdentityField] ExactDecimal? Value,
    [property: IdentityField] Guid SeriesId,
    [property: IdentityField] int Revision,
    [property: IdentityField] DateTimeOffset KnownAt);

[EconomicDefinition("iso_generation_price_v1")]
public sealed record IsoGenerationPrice(
    [property: IdentityField] Guid NodeId,
    [property: IdentityField] IsoSeriesRole Role,
    IsoLmpIntervalComponents Components,
    [property: IdentityField] Guid BatchId,
    [property: IdentityField] DateTimeOffset KnownAt)
{
    [IdentityField] public DateTimeOffset Start => Components.Start;
    [IdentityField] public DateTimeOffset End => Components.End;
    [IdentityField] public int? ProviderRevision => Components.ProviderRevision;
    [IdentityField] public UnitPrice Total => Components.TotalLmp!;
    [IdentityField] public UnitPrice Energy => Components.EnergyComponent!;
    [IdentityField] public UnitPrice Congestion => Components.CongestionComponent!;
    [IdentityField] public UnitPrice Loss => Components.MarginalLossComponent!;

    internal IntervalActual Actual => new(Start, End, Total, KnownAt, BatchId, ProviderRevision);
}

// This identity is the pricing binding. The Sides never include it in their economic terms.
[EconomicDefinition("iso_generation_evidence_v1")]
public sealed class IsoGenerationEvidence
{
    private readonly Dictionary<(IsoGenerationFactKind, DateTimeOffset), IsoGenerationFact> facts = [];
    private readonly Dictionary<(IsoSeriesRole, DateTimeOffset), IsoGenerationPrice> prices = [];
    private readonly Lazy<DefinitionIdentity> identity;
    private readonly DateTimeOffset lastKnown;
    internal IsoGenerationTerms Position { get; }
    [IdentityField] public DateOnly From { get; }
    [IdentityField] public DateOnly To { get; }
    [IdentityField] public DateTimeOffset Cutoff { get; }
    [IdentityField] public ImmutableArray<IsoGenerationFact> Facts { get; }
    [IdentityField] public ImmutableArray<IsoGenerationPrice> Prices { get; }
    [IdentityField] public CurveKey? Curve { get; }
    [IdentityField] public ImmutableArray<MarketContract> Contracts { get; }
    public DefinitionIdentity Identity => identity.Value;

    public IsoGenerationEvidence(IsoGenerationTerms position, DateOnly from, DateOnly to, DateTimeOffset cutoff,
        IEnumerable<IsoGenerationFact> facts, IEnumerable<IsoGenerationPrice> prices, CurveKey? curve,
        ImmutableArray<MarketContract> contracts)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(prices);
        if (from >= to || from.Year < 2000 || to.Year > 2100)
            throw new MarketDataException("iso_generation_window", "Supply an ordered operating-day evidence window.");
        if (!TradingInstant.IsSupported(cutoff))
            throw new MarketDataException("iso_generation_cutoff", "Supply the UTC knowledge cutoff of the evidence.");
        Position = position;
        From = from;
        To = to;
        Cutoff = cutoff;
        var start = position.Clock.StartOfDay(from).ToUniversalTime();
        var end = position.Clock.StartOfDay(to).ToUniversalTime();
        var market = position.Market;

        bool OnGrid(DateTimeOffset a, DateTimeOffset b, int minutes) =>
            TradingInstant.IsSupported(a) && TradingInstant.IsSupported(b) && a >= start && b <= end &&
            b - a == TimeSpan.FromMinutes(minutes) && PowerHours.IsCell(position.Clock, a, b - a);

        var series = new Dictionary<IsoGenerationFactKind, Guid>();
        foreach (var fact in facts)
        {
            if (fact is null || !Enum.IsDefined(fact.Kind) || fact.SeriesId == Guid.Empty || fact.Revision < 1 ||
                !OnGrid(fact.Start, fact.End, fact.Kind == IsoGenerationFactKind.Award
                    ? market.DaSettlementMinutes : market.RtPhysicalSettlementMinutes) ||
                (fact.Kind != IsoGenerationFactKind.Meter && fact.Value is {} mw && mw.CompareTo(default) < 0) ||
                !this.facts.TryAdd((fact.Kind, fact.Start), fact) ||
                (series.TryGetValue(fact.Kind, out var id) ? id != fact.SeriesId : series.ContainsValue(fact.SeriesId)))
                throw new MarketDataException("iso_generation_fact",
                    "Supply one revision per native interval and distinct series for awards, instructions, availability and readings.");
            series[fact.Kind] = fact.SeriesId;
            RequireKnown(fact.KnownAt, cutoff);
            if (fact.KnownAt > lastKnown) lastKnown = fact.KnownAt;
        }
        foreach (var price in prices)
        {
            if (price is null || price.Components is null || price.NodeId != position.NodeId ||
                price.Role is not (IsoSeriesRole.DaHourlyLmp or IsoSeriesRole.RtPhysicalIntervalLmp) ||
                price.BatchId == Guid.Empty || price.ProviderRevision is not > 0 ||
                !this.prices.TryAdd((price.Role, price.Start), price))
                throw new MarketDataException("iso_generation_price",
                    "Supply one revision of the settlement node's day-ahead or physical real-time price per interval.");
            var minutes = price.Role == IsoSeriesRole.DaHourlyLmp ? market.DaSettlementMinutes : market.RtPhysicalSettlementMinutes;
            if (!OnGrid(price.Start, price.End, minutes))
                throw new MarketDataException("iso_generation_price", "The price must be on its native grid in the evidence window.");
            IsoLmpValidator.ValidateInterval(market, price.Components, minutes);
            RequireKnown(price.KnownAt, cutoff);
            if (price.KnownAt > lastKnown) lastKnown = price.KnownAt;
        }

        if (contracts.IsDefault || (curve is null && !contracts.IsEmpty) ||
            (curve is {} key && (string.IsNullOrWhiteSpace(key.Code) || key.Revision.CatalogId == Guid.Empty ||
                key.Revision.RevisionId == Guid.Empty)) ||
            contracts.Any(c => c is null || c.Key.Id == Guid.Empty || c.Key.Revision != curve?.Revision ||
                c.Interval is not null || c.DeliveryFrom >= c.DeliveryTo || c.DeliveryFrom >= to || c.DeliveryTo <= from) ||
            contracts.Select(c => c.Key).Distinct().Count() != contracts.Length)
            throw new MarketDataException("iso_generation_curve", "Supply the dated members of the selected curve overlapping the evidence window.");

        Curve = curve;
        Contracts = [..contracts.OrderBy(c => c.DeliveryFrom).ThenBy(c => c.Key.Id)];
        Facts = [..this.facts.Values.OrderBy(f => f.Start).ThenBy(f => f.Kind)];
        Prices = [..this.prices.Values.OrderBy(p => p.Start).ThenBy(p => p.Role)];
        identity = new(() => DefinitionIdentity.For(this));
    }

    internal IsoGenerationFact? Fact(IsoGenerationFactKind kind, DateTimeOffset start, DateTimeOffset cutoff) =>
        facts.TryGetValue((kind, start), out var fact) && fact.KnownAt <= cutoff ? fact : null;

    internal IsoGenerationPrice? Price(IsoSeriesRole role, DateTimeOffset start) =>
        prices.GetValueOrDefault((role, start));

    internal void RequireValueWindow(DateOnly? unpaidFrom, DateTimeOffset cutoff)
    {
        RequireKnown(lastKnown, cutoff);
        if (unpaidFrom is {} day && (day < From || Position.To > To))
            throw new MarketDataException("iso_generation_window",
                $"Load {Position.Resource.Code} evidence from {day:yyyy-MM-dd} through {Position.To.AddDays(-1):yyyy-MM-dd}.");
    }

    private static void RequireKnown(DateTimeOffset at, DateTimeOffset cutoff)
    {
        if (!TradingInstant.IsSupported(at) || at > cutoff)
            throw new MarketDataException("iso_generation_cutoff", "Generation evidence must be known by the selected knowledge cutoff.");
    }
}
