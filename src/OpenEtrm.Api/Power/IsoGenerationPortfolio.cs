using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api.Power;

internal sealed class IsoGenerationPositions : IProductPositionContribution
{
    public string Key => IsoGenerationPortfolio.Type;
    public ImmutableArray<string> HeadCheckInstrumentTypes { get; } = [IsoGenerationPortfolio.Type];

    public async Task ReadFactsAsync(PositionFactsContext context, List<(int Reference, TradePositionFact Position)> facts,
        HashSet<Guid> references, CancellationToken ct)
    {
        foreach (var row in await IsoGenerationStore.Positions(context.Connection, context.Manifest.CatalogId,
                     context.BookIds, context.PortfolioIds, null, null, ct))
        {
            var b = IsoGenerationStore.Booking(row);
            references.Add(b.IsoReferenceCatalogId);
            context.AddFact(row.GetProperty("head"), Key, IsoGenerationBlotter.Label(b, row),
                b.DeliveryFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                b.DeliveryTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "1", "whole position",
                TradeTerms.Commodity(row, name: "commodityName", code: "commodity"));
        }
    }

    public async Task<(ImmutableArray<JsonElement> Rows, bool AllAvailable)> ReadRiskTradeChoicesAsync(
        NpgsqlConnection connection, Guid catalogId, ImmutableArray<Guid> books, ImmutableArray<Guid>? tradeIds, CancellationToken ct)
    {
        var rows = await PreviewDatabase.Rows(connection, """
            SELECT (value->'head'||jsonb_build_object('product','iso_generation'))::text
            FROM jsonb_array_elements(security.iso_generation_positions($1,$2::uuid[],'{}',NULL,NULL))
            WHERE $3::uuid[] IS NULL OR (value#>>'{head,trade_id}')::uuid=ANY($3::uuid[])
            """, [catalogId, books.ToArray(), (object?)tradeIds?.ToArray() ?? DBNull.Value], ct);
        return (rows, true);
    }
}

internal sealed class IsoGenerationPortfolio : IProductPnlLedger
{
    internal const string Type = "iso_generation";
    internal const string Measure = "iso_generation_present_value";
    internal const string MeasureLabel = "Unpaid generation revenue";
    public string Key => Type;
    public int EvidenceOrder => 80;
    public void ValidatePolicy(PortfolioValuationPolicy policy) { }

    public Task<ImmutableArray<AccountingFlow>> ReadLedger(PreviewDatabase database, NpgsqlConnection connection,
        InputFrame frame, DateTimeOffset knownAt, ImmutableArray<RiskTradeChoice> trades, CancellationToken ct) =>
        new IsoGenerationStore(database).Ledger(connection, frame, knownAt, trades, ct);

    public async Task<ProductPortfolioPreparation?> PrepareAsync(PortfolioPrepareContext context, CancellationToken ct)
    {
        var rows = await IsoGenerationStore.Positions(context.Connection, context.Database.Manifest.CatalogId,
            context.BookIds, [], null, null, ct);
        var selected = rows.Where(row => context.Selection is null ||
            context.Selection.Ids.Contains(row.GetProperty("head").Id("trade_id"))).ToImmutableArray();
        if (selected.IsEmpty) return null;
        return await Prepare(context.Connection, context.Database, context.Frame, context.KnownAt, selected,
            MarketInputSelection.WithRoot(context.Data, context.Frame, context.Supplemental), context.RequireRetainedGraphs, ct, includeAccounting: true);
    }

    private static async Task<ProductPortfolioPreparation> Prepare(NpgsqlConnection connection, PreviewDatabase database,
        InputFrame frame, DateTimeOffset knownAt, ImmutableArray<JsonElement> rows,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinned, CancellationToken ct, bool includeAccounting)
    {
        if (frame.ContextId is not { } context) throw new PreviewDeniedException();
        var store = new IsoGenerationStore(database);
        var sources = ImmutableArray.CreateBuilder<PortfolioProductSource>();
        var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
        var positions = rows.Select(row => (Row: row, Booking: IsoGenerationStore.Booking(row)));
        foreach (var group in positions.GroupBy(p => p.Booking.DefinitionRevisionId).OrderBy(g => g.Key))
        {
            var exact = await MarketInputSelection.ExactSource(database, connection, group.Key, ct);
            var source = await MarketInputSelection.Resolve(database, connection, frame, exact, supplied, requirePinned, ct);
            MarketInputSelection.Require(source, frame, exact);
            var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), context, knownAt);
            var identities = new InstrumentIdentityMap(database.Manifest.CatalogId);
            var trades = ImmutableArray.CreateBuilder<Trade>();
            var accounting = ImmutableDictionary.CreateBuilder<MeasureBinding, BindingAccountingFacts>();
            foreach (var (row, booking) in group)
            {
                AsyncReadVisibility.Bundle(database.Manifest with
                {
                    RevisionId = group.Key,
                    ReferenceCatalogId = booking.IsoReferenceCatalogId,
                    ReferenceRevisionId = booking.IsoReferenceRevisionId
                });
                var head = row.GetProperty("head");
                var trade = head.Id("trade_id");
                var binding = head.Id("binding_id");
                var instrument = identities.Retain(await store.Instrument(connection, row, booking, source.Data, snapshot, ct));
                if (includeAccounting && await store.Accounting(connection, head, instrument.DayAhead.Position,
                        context, snapshot.ValuationAt, knownAt, false, ct) is { } facts)
                    accounting.Add(new(trade, binding), facts);
                var quantity = instrument.UnitQuantity;
                trades.Add(new(trade, booking.BookId, [new TradeInstrument(binding, instrument, quantity)]));
                evidence.Add(new(trade, TradePositionFacts.Integer(head, "revision"), binding, instrument.Id,
                    instrument.Id, booking.BookId, Measure, group.Key, TradePositionFacts.Integer(head, "publication_order"), quantity)
                {
                    TradeReference = TradingReference.Trade(head),
                    InstrumentReference = TradingReference.Instrument(head),
                    InstrumentType = Type
                });
            }
            // As for ISO virtuals, carry contractual amounts at par. The generation
            // Sides own the due boundary and declare only open deviation marks.
            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted))
                { AccountingFacts = accounting.ToImmutable() };
            sources.Add(new(source.Data, source.Frame, snapshot, ValuationPortfolio.FromTrades(trades.ToImmutable(), setup), Measure));
        }
        return new(sources.ToImmutable(), evidence.ToImmutable());
    }

    internal static async Task<string> Value(BlotterRunContext run, JsonElement row, CancellationToken ct)
    {
        if (run.Frame.ContextId is not { } id) throw new PreviewDeniedException();
        var context = PinnedContext.Exact((await new KnowledgeResolver(run.Database.Manifest.CatalogId)
            .Read(run.Connection, id, ct)).Context);
        var prepared = await Prepare(run.Connection, run.Database, run.Frame, SchedulePreview.ParseAt(context.KnownAt),
            [row], [(run.Data, run.Frame)], false, ct, includeAccounting: false);
        var source = prepared.Sources.Single();
        var dependencies = source.Portfolio.Declare(source.Snapshot).SelectMany(c => c.Dependencies).Distinct().ToImmutableArray();
        var market = await CustomCurves.PrepareMarket(run.Connection, run.Database, source.Data, source.Frame,
            source.Snapshot, context, source.Portfolio.Instruments, dependencies,
            CustomCurves.MarketPreparation.ValuationDependencies, ct, activePrices: []);
        var connected = RiskEngine.PrepareConnected(market.Valuation, market.Bindings, [source.Portfolio], market.Authority, ct);
        return RiskEngine.CalculateExact(connected, [], RiskEngine.ExactNumericalPolicy, ct, RiskDetail.Holdings)
            .Groups.Single().BasePositions.Single().Value.ToExactString();
    }
}
