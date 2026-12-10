using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.Shared.Temporal;

namespace OpenEtrm.Api;

public static class IsoVirtualRoutes
{
    public static void MapIsoVirtuals(
        this RouteGroupBuilder api,
        PreviewDatabase database,
        CustomCurveOperation operation)
    {
        api.MapGet("/iso/virtuals/operating-hours", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadTrades",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_virtual_input", "snapshotId", "iso", "operatingDate", "isoReferenceCatalogId", "isoReferenceRevisionId"),
                async (connection, _, ct) =>
                {
                    var q = context.Request.Query;
                    var iso = SingleParam(q, "iso", "iso_virtual_market_missing") ?? "";
                    var opDate = SingleParam(q, "operatingDate", "iso_virtual_date") ?? "";
                    var refCat = ParseOptionalGuid(SingleParam(q, "isoReferenceCatalogId", "iso_virtual_input"), "iso_virtual_input");
                    var refRev = ParseOptionalGuid(SingleParam(q, "isoReferenceRevisionId", "iso_virtual_input"), "iso_virtual_input");
                    return Results.Ok(await new IsoVirtualStore(database).ReadOperatingHours(connection, iso, opDate, refCat, refRev, ct));
                })));

        api.MapPost("/iso/virtuals/book", (HttpContext context, BookIsoVirtualRequest request) =>
            operation(context, "BookTrade", request.SnapshotId,
                async (connection, pin, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    var executedAt = pin.Frame?.At ?? IsoFtrStore.ParseTradeDateUtc(request.TradeDate);
                    return Results.Ok(await new IsoVirtualStore(database).BookVirtual(connection, request, executedAt, ct));
                },
                async (connection, ct) =>
                {
                    if (request.RequestId == Guid.Empty) return null;
                    var replayed = await new IsoVirtualStore(database).CheckRequestReplay(
                        connection, "BookTrade", request.RequestId, "book_virtual",
                        IsoVirtualStore.BuildBookVirtualEnvelope(request), ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                }));

        api.MapGet("/iso/virtuals/trades", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadTrades",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_virtual_input", "snapshotId", "iso", "operatingDate", "tradeId"),
                async (connection, pin, ct) =>
                {
                    var q = context.Request.Query;
                    var frame = await ResolveAndBindTradeRead(connection, database, pin, ct);
                    var tradeId = ParseOptionalGuid(SingleParam(q, "tradeId", "iso_virtual_input"), "iso_virtual_input");
                    return Results.Ok(await new IsoVirtualStore(database).ReadTrades(
                        connection, frame,
                        SingleParam(q, "iso", "iso_virtual_input"),
                        SingleParam(q, "operatingDate", "iso_virtual_input"),
                        tradeId, ct));
                })));

        api.MapGet("/iso/virtuals/trades/{tradeId:guid}", (HttpContext context, Guid tradeId) =>
            operation(context, "ReadTrades",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_virtual_input", "snapshotId"),
                async (connection, pin, ct) =>
                {
                    var frame = await ResolveAndBindTradeRead(connection, database, pin, ct);
                    return Results.Ok(await new IsoVirtualStore(database).ReadTradeDetail(connection, frame, tradeId, ct));
                }));

        api.MapPost("/iso/virtuals/awards/import", (HttpContext context, ImportIsoVirtualAwardsRequest request) =>
            operation(context, "ImportObservations", null,
                async (connection, _, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    return Results.Ok(await new IsoVirtualStore(database).StageAwards(connection, request, ct));
                },
                async (connection, ct) =>
                {
                    if (request.RequestId == Guid.Empty) return null;
                    var replayed = await new IsoVirtualStore(database).CheckRequestReplay(
                        connection, "ImportObservations", request.RequestId, "stage_virtual_awards",
                        IsoVirtualStore.BuildStageAwardsEnvelope(request), ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                }));

        api.MapGet("/iso/virtuals/awards/batches", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadTrades",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_virtual_input", "snapshotId", "iso", "operatingDate"),
                async (connection, _, ct) =>
                {
                    var q = context.Request.Query;
                    return Results.Ok(await new IsoVirtualStore(database).ReadAwardBatches(
                        connection,
                        SingleParam(q, "iso", "iso_virtual_input"),
                        SingleParam(q, "operatingDate", "iso_virtual_input"),
                        ct));
                })));

        api.MapPost("/iso/virtuals/awards/book", (HttpContext context, BookStagedIsoVirtualAwardsRequest request) =>
            operation(context, "BookTrade", request.SnapshotId,
                async (connection, pin, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    var executedAt = pin.Frame?.At ?? IsoFtrStore.ParseTradeDateUtc(request.TradeDate);
                    return Results.Ok(await new IsoVirtualStore(database).BookStagedAwards(connection, request, executedAt, ct));
                },
                async (connection, ct) =>
                {
                    if (request.RequestId == Guid.Empty) return null;
                    var replayed = await new IsoVirtualStore(database).CheckRequestReplay(
                        connection, "BookTrade", request.RequestId, "book_staged_batch",
                        IsoVirtualStore.BuildBookStagedBatchEnvelope(request), ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                }));

        api.MapPost("/iso/virtuals/determinations/record", (HttpContext context, RecordIsoVirtualDeterminationRequest request) =>
            operation(context, "AmendTrade", request.SnapshotId,
                async (connection, pin, ct) =>
                {
                    context.Items["iso_write_attempted"] = true;
                    var store = new IsoVirtualStore(database);
                    // Read + evaluate inside TemporaryView savepoint so market_context_id reverts to NULL (current_write_context() = true) before the write RPC (P0-1)
                    var writePayload = await database.TemporaryView(connection, "iso_virtual_det_read", async () =>
                    {
                        var frame = await ResolveAndBindTradeRead(connection, database, pin, ct)
                            ?? throw new MarketDataException("iso_virtual_determination", "Supply an active snapshotId to evaluate and record a DART settlement determination.");
                        return await store.BuildDeterminationWritePayload(connection, frame, request, ct);
                    }, ct);
                    return Results.Ok(await store.WriteDetermination(connection, request.RequestId, writePayload, ct));
                },
                async (connection, ct) =>
                {
                    if (request.RequestId == Guid.Empty) return null;
                    var replayed = await new IsoVirtualStore(database).CheckRequestReplay(
                        connection, "AmendTrade", request.RequestId, "record_virtual_determination",
                        IsoVirtualStore.BuildRecordDeterminationEnvelope(request), ct);
                    return replayed is { } hit ? Results.Ok(hit) : null;
                }));

        api.MapGet("/iso/virtuals/determinations", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadTrades",
                SnapshotWithAllowedKeys(context.Request.Query, "iso_virtual_input", "snapshotId", "iso", "tradeId"),
                async (connection, pin, ct) =>
                {
                    _ = await ResolveAndBindTradeRead(connection, database, pin, ct);
                    var q = context.Request.Query;
                    var tradeId = ParseOptionalGuid(SingleParam(q, "tradeId", "iso_virtual_input"), "iso_virtual_input");
                    return Results.Ok(await new IsoVirtualStore(database).ReadDeterminations(
                        connection,
                        SingleParam(q, "iso", "iso_virtual_input"),
                        tradeId, ct));
                })));
    }

    private static async Task<InputFrame?> ResolveAndBindTradeRead(
        Npgsql.NpgsqlConnection connection,
        PreviewDatabase database,
        PinnedContext? pin,
        CancellationToken ct)
    {
        var catalog = database.Manifest.CatalogId;
        if (pin?.Context is { } historicalCtx)
        {
            await PinnedContext.BindExact(connection, catalog, historicalCtx, ct);
            if (pin.CalculationFrame is { ContextId: not null } calc)
            {
                await TradingContext.Bind(connection, catalog, calc, historicalCtx, ct);
                return calc;
            }
            var endOfDay = UserTime.EndOfDay(PublishedSchedules.ContextDate(historicalCtx), "UTC");
            await TradingContext.Bind(connection, catalog, historicalCtx, endOfDay, ct);
            return null;
        }
        if (pin?.Frame is not { } frame)
            return null;

        var captured = (await new KnowledgeResolver(catalog).Capture(
            connection,
            new ContextCaptureRequest(frame.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null, "current"),
            ct)).Context;
        var boundFrame = frame with { ContextId = captured.ContextId };
        await PinnedContext.BindExact(connection, catalog, captured, ct);
        await TradingContext.Bind(connection, catalog, boundFrame, captured, ct);
        return boundFrame;
    }

    private static Guid? SnapshotWithAllowedKeys(IQueryCollection query, string code, params string[] allowedKeys)
    {
        var allowed = new HashSet<string>(allowedKeys, StringComparer.Ordinal);
        foreach (var key in query.Keys)
        {
            if (!allowed.Contains(key))
                throw new MarketDataException(code, $"Unsupported query parameter '{key}'.");
            if (query[key].Count > 1)
                throw new MarketDataException(code, $"Query parameter '{key}' must appear at most once.");
        }
        return ContextVersions.SnapshotId(query);
    }

    private static string? SingleParam(IQueryCollection query, string name, string code)
    {
        if (!query.TryGetValue(name, out var values) || values.Count == 0) return null;
        if (values.Count > 1) throw new MarketDataException(code, $"Query parameter '{name}' must appear at most once.");
        var s = values[0]?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static Guid? ParseOptionalGuid(string? value, string code)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Guid.TryParse(value, out var parsed) || parsed == Guid.Empty)
            throw new MarketDataException(code, $"Invalid UUID parameter '{value}'.");
        return parsed;
    }
}
