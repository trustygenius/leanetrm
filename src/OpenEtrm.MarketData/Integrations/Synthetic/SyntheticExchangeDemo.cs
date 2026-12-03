using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Integrations.Synthetic;

public enum SyntheticExchange { Cme = 1, Ice }

public sealed record SyntheticExchangeResult(
    SyntheticExchange Exchange, ExchangeSettlement Settlement, ClearingMarginRequest Request, ClearingMarginReceipt Margin);

public static class SyntheticExchangeDemo
{
    private static readonly DateTimeOffset MarketCut = new(2026, 1, 20, 20, 0, 0, TimeSpan.Zero);
    public static DateTimeOffset OriginalCutoff => MarketCut.AddMinutes(20);
    public static DateTimeOffset CorrectedCutoff => OriginalCutoff.AddDays(1);

    public static async Task<SyntheticExchangeResult> Run(
        SyntheticExchange exchange, DateTimeOffset knownAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (venue, originalPrice, correctedPrice, lotSize, firstLots, secondLots) = exchange switch
        {
            SyntheticExchange.Cme => ("cme", "80", "84", "10", 3, -1),
            SyntheticExchange.Ice => ("ice", "50", "55", "5", -4, 1),
            _ => throw new MarketDataException("synthetic_exchange", "Select the synthetic CME or ICE exchange.")
        };

        Guid Id(string key) => ContractIdentity.FromCanonical($"synthetic-exchange-demo-v1:{venue}:{key}");
        var reference = new ReferenceRevision(Id("catalog"), Id("reference"));
        var definitions = new DefinitionRevision(reference.CatalogId, Id("definitions"));
        ReferenceKey Ref(string code) => new(reference, code);

        var source = Ref($"synthetic-{venue}-settlements-v1");
        var currency = Ref("XTS");
        var quantity = new QuantitySpecification(Ref("test-quantity"), Ref("test-commodity"), Ref("test-basis"),
            Ref("test-unit"), Ref("test-dimension"));
        var tick = ExactDecimal.Parse("0.01");
        var quote = new QuoteSpecification(Ref("test-quote"), QuoteKind.Outright, currency, quantity.Key,
            ExactDecimal.Parse("1"), tick, tick, ExactDecimal.Parse("0.01"), ExactDecimal.Parse("1000"));
        var from = new DateOnly(2026, 2, 1);
        var to = new DateOnly(2026, 3, 1);
        var expiry = new DateTimeOffset(2026, 1, 30, 20, 0, 0, TimeSpan.Zero);
        var series = new FuturesSeriesSpecification(Ref("test-futures-series"), quantity.Key, currency, quote.Multiplier,
            tick, Ref("test-location"), Ref("test-profile"), from, to, expiry, quantity.Key, ExactDecimal.Parse(lotSize),
            LotBasis.FixedTotal, MarketCut.AddDays(-10), "cash");
        var contract = new MarketContract(new(definitions, Id("contract")), ContractKind.Future, from, to, expiry, series.Key);
        var seriesKey = new SeriesKey(definitions, Id("price-series"));
        var curve = new Curve(new(definitions, "synthetic-settlement"), quote.Key, series.Location, series.DeliveryProfile,
            new(SettlementKind.FutureSeries, null, null), CurveRule.Direct, [contract.Key], [],
            ObservationRole.DailySettlement, source, null);
        var mapping = new ExchangeSettlementMapping($"SYNTH-{venue.ToUpperInvariant()}-FUT-01", contract.Key, seriesKey,
            ObservationRole.DailySettlement, PriceUnit.FromQuote(quote));

        var day = DateOnly.FromDateTime(MarketCut.UtcDateTime);
        var knowledge = new MarketKnowledge(Id($"knowledge:{knownAt.UtcTicks}"), knownAt);
        var original = new ExchangeSettlement(source, day, mapping, PublicationState.Final, MarketCut,
            MarketCut.AddMinutes(10), OriginalCutoff, "synthetic-original-v1", ExactDecimal.Parse(originalPrice));
        var corrected = original with
        {
            PublishedAt = OriginalCutoff.AddDays(1).AddMinutes(-10), KnownAt = CorrectedCutoff,
            SourceRevision = "synthetic-correction-v2", Value = ExactDecimal.Parse(correctedPrice)
        };
        var connector = new SyntheticSettlementConnector(source, [original, corrected]);
        var settlement = (await ExchangeSettlements.Read(connector, new(source, day, knowledge, [mapping]), cancellationToken)).Single();

        var input = new InputKey(seriesKey, InputUse.Variable);
        var observation = new MarketObservation(new(reference.CatalogId, Id(settlement.SourceRevision)), seriesKey,
            settlement.Source, mapping.Role, settlement.State, settlement.ObservedAt, settlement.Value);
        var snapshot = new MarketSnapshot(Id($"snapshot:{knowledge.ContextId:D}"), definitions, MarketCut, MarketCut,
            InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, [new(input, observation)])
            .WithKnowledge(knowledge.ContextId, knowledge.KnownAt);
        var model = new CurveModel(definitions, reference, [quantity], [quote], [contract], [curve], [series], [],
            [new(seriesKey, contract.Key, quote.Key, null)]);
        var binding = new FuturesMarketBinding(Id("market-binding"), new(curve.Key, contract.Key), contract, series, quote,
            "cash", FuturesMarketBinding.Implementation);
        var fact = binding.Instrument.ResolveSettlementFact(binding, curve.Key, model, snapshot, observation.Key,
            settlement.KnownAt, settlement.ObservedAt, false);

        var run = new ClearingMarginRun(Ref(SyntheticMarginProxy.MethodCode), day, MarketCut, SyntheticMarginProxy.EngineVersion,
            "synthetic-ten-percent-v1", MarketCut.AddDays(-2), MarketCut.AddDays(-1));
        var request = new ClearingMarginRequest(Id($"margin-request:{snapshot.Id:D}"), Ref($"synthetic-{venue}-margin-v1"),
            Ref("test-clearing-account"), Ref("test-position-mapping"), run, knowledge, ClearingMarginRequirement.Initial,
            currency, [new(Id("position-1"), contract.Key, firstLots), new(Id("position-2"), contract.Key, secondLots)]);
        var proxy = new SyntheticMarginProxy(request, binding, model, snapshot, input, fact);
        var margin = await ClearingMargin.Calculate(proxy, request, cancellationToken);
        return new(exchange, settlement, request, margin);
    }
}

internal sealed class SyntheticSettlementConnector(
    ReferenceKey source, ImmutableArray<ExchangeSettlement> history) : IExchangeSettlementConnector
{
    public ReferenceKey Source => source;

    public Task<ImmutableArray<ExchangeSettlement>> Read(ExchangeSettlementRequest request, CancellationToken cancellationToken)
    {
        var selected = ImmutableArray.CreateBuilder<ExchangeSettlement>(request.Mappings.Length);
        foreach (var mapping in request.Mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var latest = history.Where(row => row.Source == request.Source && row.BusinessDate == request.BusinessDate &&
                row.Mapping == mapping && row.KnownAt <= request.Knowledge.KnownAt)
                .GroupBy(row => row.KnownAt).MaxBy(revisions => revisions.Key);
            if (latest is null)
                throw new MarketDataException("synthetic_settlement_unavailable", "No synthetic settlement revision is visible for the exact mapping, date and cutoff.");
            if (latest.Count() != 1)
                throw new MarketDataException("synthetic_settlement_conflict", "Several synthetic settlement revisions share the selected knowledge instant.");
            selected.Add(latest.Single());
        }

        return Task.FromResult(selected.MoveToImmutable());
    }
}
