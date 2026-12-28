using System.Collections.Immutable;
using System.Globalization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// Authorized retained programs enter the same portfolio/scenario engine as financial holdings.
internal static class CrudePortfolio
{
    internal static async Task<ImmutableArray<PhysicalPortfolioInput>> Prepare(NpgsqlConnection connection,
        PreviewDatabase database, InputFrame frame, ImmutableArray<CrudePosition> positions,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        if (positions.IsDefault || supplied.IsDefault || frame.ContextId is not {} contextId)
            throw Invalid("Select explicit positions and source frames under one certified calculation context.");
        if (positions.IsEmpty) return [];
        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, contextId, ct)).Context);
        var result = ImmutableArray.CreateBuilder<PhysicalPortfolioInput>();
        var store = new PhysicalCrudeStore(database);
        var retained = new RetainedScheduleStore(database);
        foreach (var group in positions.GroupBy(p => p.Definition).OrderBy(g => g.Key))
        {
            var source = await PhysicalMarketSelection.Crude.PortfolioSource(database, connection, frame, group.Key,
                [..group.Select(p => p.Reference)], supplied, requirePinnedSources, ct);
            var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), contextId, SchedulePreview.ParseAt(context.KnownAt));
            var instruments = new Dictionary<Guid, RetainedCrudeInstrument>();
            var trades = ImmutableArray.CreateBuilder<Trade>();
            var evidence = ImmutableArray.CreateBuilder<PortfolioPositionEvidence>();
            foreach (var position in group)
            {
                if (!instruments.TryGetValue(position.Binding, out var instrument))
                {
                    var assignment = await store.Metadata(connection, source.Data, position.Terms(source.Frame.Id), ct);
                    var programs = await retained.LoadPrograms(connection, position.Binding, contextId, frame.At, ct);
                    if (programs.Length != (position.Head.OptionalText("handling_fee") is null ? 2 : 3) ||
                        !programs.Select(p => p.Slot).Order().SequenceEqual(Enumerable.Range(0, programs.Length)))
                        throw Invalid("Every held crude instrument requires its complete retained delivery and cash programs.");
                    var members = programs.OrderBy(p => p.Slot).Select(p => new RetainedCrudeMember(p.SideId,
                        ExactDecimal.Parse(position.Head.Text(p.Slot switch { 0 => "direction", 1 => "consideration_direction", _ => "handling_fee_direction" })), p.Program)).ToImmutableArray();
                    instrument = new(position.Binding, assignment, members,[..programs.SelectMany(p=>BookedScheduleLookups.Assessments(source.Data,p.Program))]);
                    instruments.Add(position.Binding, instrument);
                }
                var signs = new[] { "direction", "consideration_direction", "handling_fee_direction" };
                if (instrument.Members.Where((member, slot) => member.Coefficient != ExactDecimal.Parse(position.Head.Text(signs[slot]))).Any())
                    throw Invalid("A retained instrument identity cannot be reused with different membership directions.");
                if (instrument.Currency != position.Currency || instrument.UnitQuantity.Specification != position.Quantity)
                    throw Invalid("The held quantity and currency must match the exact retained assignment.");
                var quantity = new Quantity(position.TotalQuantity, position.Quantity);
                var book = position.Book.Id("id");
                trades.Add(new(position.Trade, book, [new(position.Binding, instrument, quantity)]));
                evidence.Add(new(position.Trade, int.Parse(position.Head.Text("revision"), CultureInfo.InvariantCulture),
                    position.Binding, position.Binding, position.Binding, book, CrudePositions.Measure, group.Key,
                    int.Parse(position.Head.Text("publication_order"), CultureInfo.InvariantCulture), quantity)
                {
                    TradeReference = TradingReference.Trade(position.Head),
                    InstrumentReference = TradingReference.Instrument(position.Head), InstrumentType = CrudePositions.Type
                });
            }
            var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), new(ValuationMeasure.PresentValue,
                ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted)));
            result.Add(new(source.Data, source.Frame, snapshot, portfolio, evidence.ToImmutable(), context,
                static i => ((RetainedCrudeInstrument)i).ActivePrices, Excludable));
        }
        return result.ToImmutable();
    }

    internal static bool Excludable(string reason) =>
        reason == "crude_delivery_lifecycle" || PhysicalPortfolioInput.MissingPrice(reason);

    private static MarketDataException Invalid(string message) => new("crude_market_context", message);
}
