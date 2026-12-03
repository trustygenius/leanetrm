using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Integrations;

public enum ClearingMarginRequirement { Initial = 1, Maintenance }

public sealed record ClearingMarginPosition(Guid PositionId, ContractKey Contract, long SignedLots);

public sealed record ClearingMarginRun(
    ReferenceKey Method, DateOnly BusinessDate, DateTimeOffset MarketCut, string EngineVersion,
    string ParametersRevision, DateTimeOffset PublishedAt, DateTimeOffset KnownAt);

public sealed record ClearingMarginRequest(
    Guid RequestId, ReferenceKey Connection, ReferenceKey Account, ReferenceKey PositionMapping,
    ClearingMarginRun Run, MarketKnowledge Knowledge, ClearingMarginRequirement Requirement,
    ReferenceKey Currency, ImmutableArray<ClearingMarginPosition> Positions);

public sealed record ClearingMarginComponent(string Code, Money Amount);

public sealed record ClearingMarginReceipt(
    Guid RequestId, ReferenceKey Connection, ClearingMarginRun Run, string ResultId,
    ClearingMarginRequirement Requirement, Money Total, ImmutableArray<ClearingMarginComponent> Components);

public interface IClearingMarginCalculator
{
    ReferenceKey Connection { get; }
    ReferenceKey Method { get; }
    Task<ClearingMarginReceipt> Calculate(ClearingMarginRequest request, CancellationToken cancellationToken);
}

public static class ClearingMargin
{
    public static async Task<ClearingMarginReceipt> Calculate(
        IClearingMarginCalculator calculator, ClearingMarginRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateRequest(calculator, request);

        var receipt = await calculator.Calculate(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (receipt is null || receipt.RequestId != request.RequestId || receipt.Connection != request.Connection ||
            receipt.Run != request.Run || receipt.Requirement != request.Requirement || string.IsNullOrWhiteSpace(receipt.ResultId) ||
            receipt.Total is null || receipt.Total.Currency != request.Currency || receipt.Total.Amount.CompareTo(default) < 0 ||
            receipt.Components.IsDefault || receipt.Components.Any(component => component is null ||
                string.IsNullOrWhiteSpace(component.Code) || component.Amount?.Currency != request.Currency) ||
            receipt.Components.DistinctBy(component => component.Code).Count() != receipt.Components.Length)
            throw new MarketDataException("clearing_margin_evidence", "The calculation receipt must match the pinned request and provide exact currency and result evidence.");

        return receipt;
    }

    private static void ValidateRequest(IClearingMarginCalculator calculator, ClearingMarginRequest request)
    {
        Money.RequireKey(request.Connection);
        Money.RequireKey(request.Account);
        Money.RequireKey(request.PositionMapping);
        Money.RequireKey(request.Currency);
        var run = request.Run;
        if (run is null || request.Knowledge is null || request.RequestId == Guid.Empty ||
            calculator.Connection != request.Connection || calculator.Method != run.Method ||
            run.BusinessDate == default || run.MarketCut == default || run.PublishedAt == default ||
            !TradingInstant.IsSupported(run.MarketCut) || !TradingInstant.IsSupported(run.PublishedAt) ||
            !TradingInstant.IsSupported(run.KnownAt) || run.MarketCut > request.Knowledge.KnownAt ||
            run.PublishedAt > run.KnownAt || run.KnownAt > request.Knowledge.KnownAt ||
            string.IsNullOrWhiteSpace(run.EngineVersion) || string.IsNullOrWhiteSpace(run.ParametersRevision) ||
            !Enum.IsDefined(request.Requirement) || request.Positions.IsDefaultOrEmpty ||
            request.Positions.Any(position => position is null || position.PositionId == Guid.Empty ||
                position.Contract.Id == Guid.Empty || position.Contract.Revision.CatalogId == Guid.Empty ||
                position.Contract.Revision.RevisionId == Guid.Empty || position.SignedLots == 0) ||
            request.Positions.DistinctBy(position => position.PositionId).Count() != request.Positions.Length)
            throw new MarketDataException("clearing_margin_request", "Select the exact margin method, dated inputs, knowledge context and complete listed position manifest.");
        Money.RequireKey(run.Method);
    }
}
