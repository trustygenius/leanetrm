using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Crude;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.Api;

// How a run values crude in store: the price named for each book, grade and custody point, without discounting.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrudeOwnedValuationPolicy([property: JsonRequired] string Implementation, [property: JsonRequired] string Price)
{
    public const string Version = "crude_owned_mark_to_market_v1", NamedPrice = "named_price_by_book_grade_and_custody_point_v1";
    public static CrudeOwnedValuationPolicy Current => new(Version, NamedPrice);
    public void Validate()
    {
        if (this != Current) throw new MarketDataException("portfolio_policy", "Select the supported valuation of crude in store and its price source explicitly.");
    }
}

// Every crude position grouped by its exact market, and the owned barrels that no price can value yet.
internal sealed record CrudePortfolioInputs(ImmutableArray<PhysicalPortfolioInput> Groups, ImmutableArray<ExcludedPosition> Unpriced);

// Authorized retained programs enter the same portfolio/scenario engine as financial holdings.
internal static class CrudePortfolio
{
    // The delivery window has ended with barrels that were neither accepted nor released.
    internal const string Unresolved = "crude_delivery_unresolved";
    // Nobody has named a price for the barrels in store, that price has expired, it is quoted in another quantity definition, or the
    // selected close holds nothing from its published definition.
    internal const string PriceMissing = "crude_stock_price_missing", PriceExpired = "crude_stock_price_expired", PriceUnit = "crude_stock_price_unit",
        PriceUnmarked = "crude_stock_price_unmarked";

    internal static async Task<CrudePortfolioInputs> Prepare(NpgsqlConnection connection,
        PreviewDatabase database, InputFrame frame, ImmutableArray<CrudePosition> positions, ImmutableDictionary<Guid, CrudeHeldTrade> held,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        var contracts = await Contracts(connection, database, frame, positions, held, supplied, requirePinnedSources, ct);
        var store = await Store(connection, database, frame, positions, held, supplied, requirePinnedSources, ct);
        return new([..contracts, ..store.Groups], store.Unpriced);
    }

    internal static async Task<CrudePortfolioInputs> Store(NpgsqlConnection connection,
        PreviewDatabase database, InputFrame frame, ImmutableArray<CrudePosition> positions, ImmutableDictionary<Guid, CrudeHeldTrade> held,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        var owned = positions.Where(p => held.TryGetValue(p.Trade, out var now) && now.Owned.Amount != default)
            .Select(p => (Position: p, Barrels: held[p.Trade].Owned)).ToImmutableArray();
        if (owned.IsEmpty) return new([], []);
        var prices = CrudeStockPriceStore.Current(await CrudeStockPriceStore.Read(connection, database.Manifest.CatalogId, owned.Select(p => p.Position.Book.Id("id")), ct));
        return await At(connection, database, frame, owned, prices, supplied, requirePinnedSources, ct);
    }

    // The barrels of each trade at the price given for their place, or the reason that they have none.
    internal static async Task<CrudePortfolioInputs> At(NpgsqlConnection connection, PreviewDatabase database, InputFrame frame,
        ImmutableArray<(CrudePosition Position, Quantity Barrels)> owned, ImmutableDictionary<CrudeStockPlace, CrudeStockPrice> prices,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        var unpriced = ImmutableArray.CreateBuilder<ExcludedPosition>();
        var priced = ImmutableArray.CreateBuilder<(CrudePosition Position, CrudeStockPrice Price, Quantity Barrels)>();
        foreach (var (position, barrels) in owned)
        {
            var price = prices.GetValueOrDefault(position.Place);
            var reason = price is null ? PriceMissing : price.ExpiryAt <= frame.At ? PriceExpired :
                price.Currency.Code == position.Currency.Code && await CrudeStockPriceStore.SameQuantity(connection, barrels.Specification, price.Quantity, ct) ? null : PriceUnit;
            if (reason is null) priced.Add((position, price!, new(barrels.Amount, price!.Quantity)));
            else unpriced.Add(Unpriced(position, reason));
        }
        var groups = await Owned(connection, database, frame, priced.ToImmutable(), unpriced, supplied, requirePinnedSources, ct);
        return new(groups, unpriced.ToImmutable());
    }

    private static ExcludedPosition Unpriced(CrudePosition position, string reason) =>
        new(position.Trade, position.StoreBinding, position.Book.Id("id"), TradingReference.Trade(position.Head), CrudePositions.StoreType, reason);

    // Barrels in store are worth the price somebody named for their place. They have no payment, so no discount applies.
    private static async Task<ImmutableArray<PhysicalPortfolioInput>> Owned(NpgsqlConnection connection, PreviewDatabase database, InputFrame frame,
        ImmutableArray<(CrudePosition Position, CrudeStockPrice Price, Quantity Barrels)> priced, ImmutableArray<ExcludedPosition>.Builder unpriced,
        ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        if (priced.IsEmpty) return [];
        var context = PinnedContext.Exact((await new KnowledgeResolver(database.Manifest.CatalogId).Read(connection, frame.ContextId!.Value, ct)).Context);
        var result = ImmutableArray.CreateBuilder<PhysicalPortfolioInput>();
        foreach (var group in priced.GroupBy(p => p.Price.Definition).OrderBy(g => g.Key))
        {
            if (await StockSource(connection, database, frame, group.Key, [..group.Select(p => p.Price.Quantity.Revision)], supplied, requirePinnedSources, ct) is not {} source)
            {
                unpriced.AddRange(group.Select(p => Unpriced(p.Position, PriceUnmarked)));
                continue;
            }
            var snapshot = MarketSnapshotBinding.Bind(source.Data.Snapshot(source.Frame), context.ContextId!.Value, SchedulePreview.ParseAt(context.KnownAt));
            var stock = group.Select(p => p.Price).DistinctBy(p => p.Mark).ToImmutableDictionary(p => p.Mark, p => p.Stock());
            var trades = group.Select(p => new Trade(p.Position.Trade, p.Position.Book.Id("id"),
                [new(p.Position.StoreBinding, stock[p.Price.Mark], p.Barrels, retainedInstrumentId: p.Position.Binding)])).ToImmutableArray();
            result.Add(new(source.Data, source.Frame, snapshot, ValuationPortfolio.FromTrades(trades, Setup(ImmutableDictionary<MeasureBinding, IBindingValuationState>.Empty)),
                [..group.Select(p => Fact(p.Position, p.Position.StoreBinding, stock[p.Price.Mark].Id, group.Key, p.Barrels, CrudePositions.StoreType))],
                context, static _ => [], Excludable));
        }
        return result.ToImmutable();
    }

    // A close holds only the definitions that it recorded, and somebody can name a price from another one. That leaves these barrels without
    // a value and says nothing about the rest of the book. A replay gets every source its run used, so one it was not given was missing
    // there too, and the replay must then report the same barrels as left out.
    private static async Task<(PreviewData Data, InputFrame Frame)?> StockSource(NpgsqlConnection connection, PreviewDatabase database, InputFrame frame,
        Guid definition, ImmutableArray<ReferenceRevision> references, ImmutableArray<(PreviewData Data, InputFrame Frame)> supplied, bool requirePinnedSources, CancellationToken ct)
    {
        if (requirePinnedSources && supplied.All(s => s.Data.DefinitionRevision.RevisionId != definition)) return null;
        try { return await PhysicalMarketSelection.Crude.PortfolioSource(database, connection, frame, definition, references, supplied, requirePinnedSources, ct); }
        catch (MarketDataException error) when (error.Code == "market_inputs_missing") { return null; }
    }

    private static ValuationSetup Setup(ImmutableDictionary<MeasureBinding, IBindingValuationState> states) => new(ValuationMeasure.PresentValue,
        ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted)) { BindingStates = states };

    private static PortfolioPositionEvidence Fact(CrudePosition position, Guid binding, Guid valuation, Guid definition, Quantity quantity, string type) =>
        new(position.Trade, int.Parse(position.Head.Text("revision"), CultureInfo.InvariantCulture), binding, position.Binding, valuation,
            position.Book.Id("id"), CrudePositions.Measure, definition, int.Parse(position.Head.Text("publication_order"), CultureInfo.InvariantCulture), quantity)
        {
            TradeReference = TradingReference.Trade(position.Head),
            InstrumentReference = TradingReference.Instrument(position.Head), InstrumentType = type
        };

    private static async Task<ImmutableArray<PhysicalPortfolioInput>> Contracts(NpgsqlConnection connection,
        PreviewDatabase database, InputFrame frame, ImmutableArray<CrudePosition> positions, ImmutableDictionary<Guid, CrudeHeldTrade> held,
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
            var states = ImmutableDictionary.CreateBuilder<MeasureBinding, IBindingValuationState>();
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
                var occurrences = ImmutableArray.CreateBuilder<TradeInstrument>();
                void Hold(Instrument part, Quantity amount, string type, IBindingValuationState? state)
                {
                    occurrences.Add(new(part.Id, part, amount, retainedInstrumentId: position.Binding));
                    if (state is not null) states.Add(new(position.Trade, part.Id), state);
                    evidence.Add(Fact(position, part.Id, part.Id, group.Key, amount, type));
                }
                // Once delivery starts, the contract covers only what is still open and accepted barrels keep their own cash. Fully paid
                // cash stays as a zero value, so the trade remains part of every run that selects it.
                if (!held.TryGetValue(position.Trade, out var now)) Hold(instrument, quantity, CrudePositions.Type, null);
                else
                {
                    var (open, accepted) = (now.Quantities.Open, now.Quantities.Accepted);
                    if (open.Amount != default) Hold(instrument, open, CrudePositions.Type, new UndeliveredState(position.Trade, position.Binding, book, open));
                    if (accepted.Amount != default)
                    {
                        var cash = instrument.AcceptedCash();
                        Hold(cash, accepted, CrudePositions.CashType, new AcceptedCashState(position.Trade, cash.Id, book, accepted, now.Quantities.Settled));
                    }
                }
                if (occurrences.Count != 0) trades.Add(new(position.Trade, book, occurrences.ToImmutable()));
            }
            if (trades.Count == 0) continue;
            var portfolio = ValuationPortfolio.FromTrades(trades.ToImmutable(), Setup(states.ToImmutable()));
            result.Add(new(source.Data, source.Frame, snapshot, portfolio, evidence.ToImmutable(), context,
                static i => i is CrudeAcceptedCashInstrument cash ? cash.ActivePrices : ((RetainedCrudeInstrument)i).ActivePrices, Excludable));
        }
        return result.ToImmutable();
    }

    // Barrels left over after their delivery window are left out alone. For any other reason the rest of the trade goes with them: its unpaid
    // cash without the barrels it pays for would look like a loss.
    internal static ImmutableArray<PhysicalPortfolioInput> WholeTrades(ImmutableArray<PhysicalPortfolioInput> groups,
        ImmutableArray<ExcludedPosition>.Builder excluded, List<PhysicalPortfolioInput> emptied)
    {
        var refused = excluded.Where(e => CrudePositions.Holds(e.InstrumentType) && e.Reason != Unresolved)
            .GroupBy(e => e.TradeId).ToDictionary(g => g.Key, g => g.First().Reason);
        if (refused.Count == 0) return groups;
        var result = ImmutableArray.CreateBuilder<PhysicalPortfolioInput>();
        foreach (var group in groups)
        {
            excluded.AddRange(group.Evidence.Where(e => refused.ContainsKey(e.TradeId))
                .Select(e => new ExcludedPosition(e.TradeId, e.BindingId, e.BookId, e.TradeReference, e.InstrumentType, refused[e.TradeId])));
            var kept = group.Portfolio.Positions.RemoveAll(p => refused.ContainsKey(p.TradeId));
            if (kept.IsEmpty) emptied.Add(group);
            else result.Add(group.Reduce(kept));
        }
        return result.ToImmutable();
    }

    internal static bool Excludable(string reason) =>
        reason is Unresolved or PriceMissing or PriceExpired or PriceUnit or PriceUnmarked || PhysicalPortfolioInput.MissingPrice(reason);

    private static MarketDataException Invalid(string message) => new("crude_market_context", message);
}
