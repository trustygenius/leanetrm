using System.Collections.Immutable;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// The two contractual physical reports use the same base calculation. All terms,
// permissions, programs and exact native inputs are loaded before isolating prices.
internal sealed record PhysicalPortfolioInput(PreviewData Data, InputFrame Frame, MarketSnapshot Snapshot,
    ValuationPortfolio Portfolio, ImmutableArray<PortfolioPositionEvidence> Evidence, ScheduleContext Context,
    Func<Instrument, ImmutableArray<SchedulePriceTerm>> Prices, Func<string, bool> Excludable)
{
    internal ImmutableArray<SchedulePriceTerm> ActivePrices =>
        [..Portfolio.Instruments.SelectMany(i => Prices(i)).Distinct()];

    private async Task<ImmutableArray<ExactRiskPositionValue>> Base(NpgsqlConnection connection, PreviewDatabase database, CancellationToken ct)
    {
        var dependencies = Portfolio.Declare(Snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
        var market = await CustomCurves.PrepareMarket(connection, database, Data, Frame, Snapshot, Context,
            Portfolio.Instruments, dependencies, CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: ActivePrices);
        var prepared = RiskEngine.PrepareConnected(market.Valuation, market.Bindings, [Portfolio], market.Authority, ct);
        return RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings)
            .Groups.Single().BasePositions;
    }

    internal static bool MissingPrice(string reason) =>
        reason is "missing_observation" or "source_expired" or "index_fixing_missing";

    internal static void RequireReplay(ImmutableArray<ExcludedPosition> recorded, ImmutableArray<ExcludedPosition> observed)
    {
        if (recorded.Length != observed.Length || observed.Distinct().Count() != observed.Length ||
            !observed.ToHashSet().SetEquals(recorded))
            throw new MarketDataException("risk_contract", "A replay must reproduce each physical exclusion and its exact reason once.");
    }

    // The same market and terms with only these positions of it.
    internal PhysicalPortfolioInput Reduce(ImmutableArray<RiskPosition> positions)
    {
        if (positions.Length == Portfolio.Positions.Length) return this;
        var kept = positions.Select(p => (p.TradeId, p.BindingId)).ToHashSet();
        var instruments = positions.Select(p => p.ValuationId).ToHashSet();
        return this with {
            Portfolio = new([..Portfolio.Instruments.Where(i => instruments.Contains(i.Id))], positions, Portfolio.Setup.ForPositions(positions)),
            Evidence = [..Evidence.Where(e => kept.Contains((e.TradeId, e.BindingId)))]
        };
    }

    // Qualify revalues every survivor together. Only that final complete block may
    // supply rows or holdings for a shocked portfolio. No scenario is isolated.
    internal async Task<PhysicalPortfolioInput?> Qualify(NpgsqlConnection connection, PreviewDatabase database,
        ImmutableArray<ExcludedPosition>.Builder excluded, CancellationToken ct,
        Dictionary<(Guid Trade, Guid Binding), ExactMoney>? values = null)
    {
        var facts = Evidence.ToDictionary(p => (p.TradeId, p.BindingId));
        PhysicalPortfolioInput? kept = null;
        ImmutableArray<ExactRiskPositionValue> priced = [];
        async Task Value(ImmutableArray<RiskPosition> block)
        {
            var group = Reduce(block);
            priced = await group.Base(connection, database, ct);
            kept = group;
        }

        var failures = await ValuationStatus.Qualify(Portfolio.Positions, Value, ct, Excludable);
        foreach (var (position, reason) in failures)
        {
            var fact = facts[(position.TradeId, position.BindingId)];
            excluded.Add(new(fact.TradeId, fact.BindingId, fact.BookId, fact.TradeReference, fact.InstrumentType, reason));
        }
        if (failures.Length == Portfolio.Positions.Length) return null;
        if (kept is null || kept.Evidence.Length + failures.Length != Evidence.Length ||
            priced.Length != kept.Evidence.Length || !priced.Select(p => (p.TradeId, p.BindingId, p.BookId))
                .ToHashSet().SetEquals(kept.Evidence.Select(e => (e.TradeId, e.BindingId, e.BookId))))
            throw new MarketDataException("risk_contract", "Every physical holding requires exactly one base value or one explicit refusal.");
        if (values is not null)
            foreach (var p in priced) values.Add((p.TradeId, p.BindingId), p.Value);
        return kept;
    }

    internal static async Task<Dictionary<(Guid, Guid), (string? Value, string? Reason)>> Blotter(NpgsqlConnection connection, PreviewDatabase database,
        ImmutableArray<PhysicalPortfolioInput> groups, CancellationToken ct)
    {
        var values = new Dictionary<(Guid, Guid), ExactMoney>();
        var excluded = ImmutableArray.CreateBuilder<ExcludedPosition>();
        foreach (var group in groups) await group.Qualify(connection, database, excluded, ct, values);
        var rows = values.ToDictionary(p => p.Key, p => ((string?)p.Value.ToExactString(), (string?)null));
        foreach (var e in excluded) rows.Add((e.TradeId, e.BindingId), (null, e.Reason));
        return rows;
    }
}
