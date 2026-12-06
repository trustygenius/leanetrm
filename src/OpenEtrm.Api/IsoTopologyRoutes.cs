using System.Globalization;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

public static class IsoTopologyRoutes
{
    public static void MapIsoTopology(
        this RouteGroupBuilder api,
        PreviewDatabase database,
        CustomCurveOperation operation)
    {
        api.MapGet("/iso/topology", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_page_input",
                    "snapshotId", "referenceCatalogId", "referenceRevisionId", "iso", "modelId", "nodeKind", "search", "limit", "offset"),
                async (connection, pin, ct) =>
                {
                    var q = context.Request.Query;
                    var refCat = ParseOptionalGuid(SingleParam(q, "referenceCatalogId", "iso_page_input"), "iso_page_input");
                    var refRev = ParseOptionalGuid(SingleParam(q, "referenceRevisionId", "iso_page_input"), "iso_page_input");
                    var modelId = ParseOptionalGuid(SingleParam(q, "modelId", "iso_page_input"), "iso_page_input");
                    var limit = ParseOptionalInt(SingleParam(q, "limit", "iso_page_input"), 50, "iso_page_input");
                    var offset = ParseOptionalInt(SingleParam(q, "offset", "iso_page_input"), 0, "iso_page_input");
                    return Results.Ok(await new IsoTopologyStore(database).ReadTopology(
                        connection, refCat, refRev,
                        SingleParam(q, "iso", "iso_page_input"),
                        modelId,
                        SingleParam(q, "nodeKind", "iso_page_input"),
                        SingleParam(q, "search", "iso_page_input"),
                        limit, offset, ct, pin: pin));
                })));

        api.MapGet("/iso/lmp/prices", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_lmp_input",
                    "snapshotId", "sourceId", "fromUtc", "toUtc", "limit", "offset"),
                async (connection, _, ct) =>
                {
                    var q = context.Request.Query;
                    var sourceId = ParseRequiredGuid(SingleParam(q, "sourceId", "iso_lmp_input"), "iso_lmp_input");
                    var fromUtc = ParseOptionalInstant(SingleParam(q, "fromUtc", "iso_lmp_input"), "iso_lmp_input");
                    var toUtc = ParseOptionalInstant(SingleParam(q, "toUtc", "iso_lmp_input"), "iso_lmp_input");
                    var limit = ParseOptionalInt(SingleParam(q, "limit", "iso_lmp_input"), 200, "iso_lmp_input");
                    var offset = ParseOptionalInt(SingleParam(q, "offset", "iso_lmp_input"), 0, "iso_lmp_input");
                    return Results.Ok(await new IsoTopologyStore(database).ReadComponentPrices(
                        connection, sourceId, fromUtc, toUtc, limit, offset, ct));
                })));

        api.MapGet("/iso/auctions/clearing-prices", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_auction_input",
                    "snapshotId", "auctionId", "touClass", "rightType", "limit", "offset"),
                async (connection, _, ct) =>
                {
                    var q = context.Request.Query;
                    var auctionId = ParseRequiredGuid(SingleParam(q, "auctionId", "iso_auction_input"), "iso_auction_input");
                    var limit = ParseOptionalInt(SingleParam(q, "limit", "iso_auction_input"), 200, "iso_auction_input");
                    var offset = ParseOptionalInt(SingleParam(q, "offset", "iso_auction_input"), 0, "iso_auction_input");
                    return Results.Ok(await new IsoTopologyStore(database).ReadAuctionClearingPrices(
                        connection, auctionId,
                        SingleParam(q, "touClass", "iso_auction_input"),
                        SingleParam(q, "rightType", "iso_auction_input"),
                        limit, offset, ct));
                })));

        api.MapPost("/iso/tou-classes/save", (HttpContext context, SaveIsoTouClassRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SaveTouClass(connection, request, ct));
                }));

        api.MapPost("/iso/network-models/save", (HttpContext context, SaveIsoNetworkModelRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SaveNetworkModel(connection, request, ct));
                }));

        api.MapPost("/iso/nodes/save", (HttpContext context, SaveIsoPricingNodesRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SavePricingNodes(connection, request, ct));
                }));

        api.MapPost("/iso/remaps/record", (HttpContext context, RecordIsoNodeRemapRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).RecordNodeRemap(connection, request, ct));
                }));

        api.MapPost("/iso/remaps/resolve", (HttpContext context, ResolveIsoNodeRemapRequest request) =>
            operation(context, "ReadMarketData", request.SnapshotId,
                async (connection, pin, ct) =>
                    Results.Ok(await new IsoTopologyStore(database).ResolveNodeRemap(connection, request, ct, pin))));

        api.MapPost("/iso/location-links/save", (HttpContext context, SaveIsoNodeLocationLinkRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SaveNodeLocationLink(connection, request, ct));
                }));

        api.MapPost("/iso/lmp/sources/save", (HttpContext context, SaveIsoComponentSourceRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SaveComponentSource(connection, request, ct));
                }));

        api.MapPost("/iso/lmp/import", (HttpContext context, ImportIsoComponentLmpRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).ImportComponentLmps(connection, request, ct));
                }));

        api.MapPost("/iso/lmp/spread", (HttpContext context, ComputeIsoLmpSpreadRequest request) =>
            operation(context, "ReadMarketData", request.SnapshotId,
                async (connection, _, ct) =>
                    Results.Ok(await new IsoTopologyStore(database).ComputePathSpread(connection, request, ct))));

        api.MapPost("/iso/auctions/save", (HttpContext context, SaveIsoAuctionRequest request) =>
            operation(context, "WriteMarketDefinitions", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).SaveAuction(connection, request, ct));
                }));

        api.MapPost("/iso/auctions/clearing-prices/import", (HttpContext context, ImportIsoAuctionClearingPricesRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoTopologyStore(database).ImportAuctionClearingPrices(connection, request, ct));
                }));

        api.MapPost("/iso/auctions/normalize", (HttpContext context, NormalizeIsoAuctionMarkRequest request) =>
            operation(context, "ReadMarketData", request.SnapshotId,
                async (connection, _, ct) =>
                    Results.Ok(await new IsoTopologyStore(database).NormalizeAuctionMark(connection, request, ct))));
    }

    private static Guid? SnapshotWithAllowedKeys(IQueryCollection query, string code, params string[] allowedKeys)
    {
        foreach (var key in query.Keys)
        {
            if (!allowedKeys.Contains(key, StringComparer.Ordinal))
                throw new MarketDataException(code, "An unrecognized filter parameter was supplied for this ISO market query.");
        }
        return ContextVersions.SnapshotId(query);
    }

    private static string? SingleParam(IQueryCollection query, string key, string code)
    {
        if (!query.TryGetValue(key, out var values) || values.Count == 0) return null;
        if (values.Count > 1)
            throw new MarketDataException(code, "Supply each filter parameter at most once.");
        return values[0];
    }

    private static Guid ParseRequiredGuid(string? raw, string code) =>
        Guid.TryParse(raw, out var value) && value != Guid.Empty
            ? value
            : throw new MarketDataException(code, "Supply an explicit non-empty identifier.");

    private static Guid? ParseOptionalGuid(string? raw, string code)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return Guid.TryParse(raw, out var value) && value != Guid.Empty
            ? value
            : throw new MarketDataException(code, "Supply a valid identifier or leave it empty.");
    }

    private static int ParseOptionalInt(string? raw, int fallback, string code)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new MarketDataException(code, "Supply an integer page limit or offset.");
    }

    private static DateTimeOffset? ParseOptionalInstant(string? raw, string code)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return IsoIntakeParsers.ParseExplicitUtcInstant(raw, code);
    }
}
