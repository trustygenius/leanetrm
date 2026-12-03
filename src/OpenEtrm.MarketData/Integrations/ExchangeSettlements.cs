using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Integrations;

public sealed record ExchangeSettlementMapping(
    string Listing, ContractKey Contract, SeriesKey Series, ObservationRole Role, PriceUnit Unit);

public sealed record ExchangeSettlementRequest(
    ReferenceKey Source, DateOnly BusinessDate, MarketKnowledge Knowledge,
    ImmutableArray<ExchangeSettlementMapping> Mappings);

public sealed record ExchangeSettlement(
    ReferenceKey Source, DateOnly BusinessDate, ExchangeSettlementMapping Mapping, PublicationState State,
    DateTimeOffset ObservedAt, DateTimeOffset PublishedAt, DateTimeOffset KnownAt,
    string SourceRevision, ExactDecimal Value);

public interface IExchangeSettlementConnector
{
    ReferenceKey Source { get; }
    Task<ImmutableArray<ExchangeSettlement>> Read(ExchangeSettlementRequest request, CancellationToken cancellationToken);
}

public static class ExchangeSettlements
{
    public static async Task<ImmutableArray<ExchangeSettlement>> Read(
        IExchangeSettlementConnector connector, ExchangeSettlementRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Money.RequireKey(request.Source);
        if (connector.Source != request.Source || request.BusinessDate == default || request.Knowledge is null ||
            request.Mappings.IsDefaultOrEmpty || request.Mappings.Any(mapping => !ValidMapping(mapping)) ||
            request.Mappings.DistinctBy(mapping => (mapping.Series, mapping.Role)).Count() != request.Mappings.Length ||
            request.Mappings.DistinctBy(mapping => (mapping.Listing, mapping.Role)).Count() != request.Mappings.Length)
            throw new MarketDataException("exchange_settlement_request", "Select the exact source, business date, knowledge context and distinct listed settlement mappings.");

        var rows = await connector.Read(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (rows.IsDefault || rows.Length != request.Mappings.Length)
            throw new MarketDataException("exchange_settlement_coverage", "The source must return one settlement revision for each requested mapping.");

        var requested = request.Mappings.ToHashSet();
        foreach (var row in rows)
        {
            if (row is null || row.Source != request.Source || row.BusinessDate != request.BusinessDate ||
                !requested.Contains(row.Mapping) || !Enum.IsDefined(row.State) ||
                row.ObservedAt == default || !TradingInstant.IsSupported(row.ObservedAt) ||
                !TradingInstant.IsSupported(row.PublishedAt) || !TradingInstant.IsSupported(row.KnownAt) ||
                row.ObservedAt > row.PublishedAt || row.PublishedAt > row.KnownAt || row.KnownAt > request.Knowledge.KnownAt ||
                string.IsNullOrWhiteSpace(row.SourceRevision))
                throw new MarketDataException("exchange_settlement_evidence", "Settlement source, date, mapping, revision and publication evidence must match the selected request.");
        }
        if (rows.DistinctBy(row => row.Mapping).Count() != rows.Length)
            throw new MarketDataException("exchange_settlement_coverage", "The source repeated a settlement mapping.");

        return rows;
    }

    private static bool ValidMapping(ExchangeSettlementMapping? mapping) =>
        mapping is not null && !string.IsNullOrWhiteSpace(mapping.Listing) &&
        mapping.Contract.Id != Guid.Empty && mapping.Series.Id != Guid.Empty &&
        mapping.Contract.Revision.CatalogId != Guid.Empty && mapping.Contract.Revision.RevisionId != Guid.Empty &&
        mapping.Contract.Revision == mapping.Series.Revision && mapping.Unit is not null &&
        mapping.Role is ObservationRole.DailySettlement or ObservationRole.FinalContractSettlement;
}
