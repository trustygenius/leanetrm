using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using OpenEtrm.Api.Modules;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api.Power;

internal sealed class IsoGenerationBlotter : IProductBlotterContribution
{
    private const string Type = IsoGenerationPortfolio.Type;
    public string Key => Type;
    public int Order => 170;
    public ImmutableArray<string> InstrumentTypes { get; } = [Type];

    public async Task<bool> HasVisibleRevisionsAsync(NpgsqlConnection connection, Guid catalogId, CancellationToken ct) =>
        !(await IsoGenerationStore.Positions(connection, catalogId, [], [], null, null, ct)).IsEmpty;

    public async Task<IBlotterProductRun?> BeginRunAsync(BlotterRunContext context, CancellationToken ct) =>
        new Run(context, await IsoGenerationStore.Positions(context.Connection, context.Database.Manifest.CatalogId,
            context.BookIds, context.PortfolioIds, null, null, ct));

    public async Task<ImmutableArray<JsonObject>> ReadPositionAsync(BlotterRunContext context,
        TradePositionSelection selected, CancellationToken ct)
    {
        var rows = await IsoGenerationStore.Positions(context.Connection, context.Database.Manifest.CatalogId,
            [], [], selected.TradeId, null, ct);
        selected.Require(rows.Select(r => r.GetProperty("head")));
        return [await Holding(context, rows.Single(), ct)];
    }

    private sealed class Run(BlotterRunContext context, ImmutableArray<JsonElement> rows) : IBlotterProductRun
    {
        public int Positions => rows.Length;

        public async IAsyncEnumerable<ImmutableArray<JsonObject>> Units([EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                yield return [await Holding(context, row, ct)];
            }
        }
    }

    internal static string Label(GenerationBooking b, JsonElement row) => $"PJM generation · {b.Resource} ({row.Text("node")})";

    private static async Task<JsonObject> Holding(BlotterRunContext context, JsonElement row, CancellationToken ct)
    {
        var head = row.GetProperty("head");
        var b = IsoGenerationStore.Booking(row);
        var reference = new ReferenceRevision(b.IsoReferenceCatalogId, b.IsoReferenceRevisionId);
        var marketKey = $"pjm:{b.Resource}:{row.Text("node")}";
        string? presentValue = null, unavailableReason = null;
        try { presentValue = await IsoGenerationPortfolio.Value(context, row, ct); }
        catch (MarketDataException ex) when (ex.Code is "iso_generation_gap" or "iso_generation_source_ambiguous")
        {
            unavailableReason = ex.Code;
        }
        catch (MarketDataException ex) when (ex.Code is "iso_generation_curve" or "market_inputs_missing" or
            "market_inputs_not_effective" or "curve_not_selected" or "missing_observation" or "source_expired")
        {
            unavailableReason = "market_inputs_missing";
        }
        return JsonSerializer.SerializeToNode(new
        {
            booking = new
            {
                b.TradeDate, b.LegalEntityId, b.LegalEntityRevision, legalEntity = head.Text("legal_entity"),
                b.CounterpartyId, b.CounterpartyRevision, counterparty = head.Text("counterparty")
            },
            traderId = head.Id("booker_id"), trader = head.Text("booker_name"), traderCode = head.Text("booker_login"),
            tradeId = head.Id("trade_id"), bindingId = head.Id("binding_id"), instrumentId = head.Id("instrument_id"),
            revision = head.Text("revision"), tradeReference = TradingReference.Trade(head),
            instrumentReference = TradingReference.Instrument(head), b.BookId, book = head.Text("book"),
            portfolioId = head.Id("portfolio_id"), portfolio = head.Text("portfolio"),
            instrumentType = Type, contractIdentityKind = Type,
            contractId = head.Id("instrument_id"), b.DefinitionRevisionId, b.IsoAccountId, b.NodeId, b.Resource,
            b.OperatorResource, b.IsoMarketCode, b.DeliveryFrom, b.DeliveryTo, b.SettlementPolicy,
            curve = marketKey, marketKey, marketLabel = Label(b, row),
            projectionCurves = b.Mark is null ? Array.Empty<string>() : [b.Mark],
            commodity = new { code = row.Text("commodity"), name = row.Text("commodityName") },
            quantity = "1", unit = "whole position", quantityPolicy = "whole_position_v1",
            quantitySpecification = new ReferenceKey(reference, row.Text("unit")), currency = row.Text("currency"),
            currencyReference = new ReferenceKey(reference, row.Text("currencyCode")), direction = "sell", executedAt = head.Text("executed_at"),
            bookingFacts = new { implementation = head.Text("implementation"), labelCapturedAt = head.Text("label_captured_at") },
            mark = (string?)null, fixedPrice = (string?)null, priceNavigation = false,
            settlement = "unprocessed", measure = IsoGenerationPortfolio.Measure,
            measureLabel = IsoGenerationPortfolio.MeasureLabel, presentValue, unavailableReason
        }, TradingBlotter.Json)!.AsObject();
    }
}
