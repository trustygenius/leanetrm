using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DefineCurveGridRequest(
    [property: JsonRequired] Guid DefinitionRevisionId,
    [property: JsonRequired] Guid GridId,
    [property: JsonRequired] string Code,
    [property: JsonRequired] string QuoteCode,
    [property: JsonRequired] int NodeCount,
    [property: JsonRequired] int TenorCount,
    [property: JsonRequired] string TopologyBase64,
    [property: JsonRequired] string LayoutSha256);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublishCurveGridSlabRequest(
    [property: JsonRequired] string BusinessDate,
    [property: JsonRequired] Guid SlabId,
    [property: JsonRequired] Guid GridId,
    [property: JsonRequired] string SourceCode,
    [property: JsonRequired] string SourceEventId,
    [property: JsonRequired] string SourceRevisionId,
    [property: JsonRequired] string Role,
    [property: JsonRequired] string PublicationState,
    [property: JsonRequired] string ObservedAt,
    [property: JsonRequired] string ReceivedAt,
    [property: JsonRequired] string PayloadBase64,
    [property: JsonRequired] string PayloadSha256,
    Guid? CorrectsSlabId = null);

public sealed record CurveGridSlabNodeSlice(
    int NodeIndex,
    ImmutableArray<string?> Values);

public sealed record CurveGridSlabPointSlice(
    int NodeStart,
    int RequestedNodeCount,
    int ReturnedNodeCount,
    int TenorCount,
    bool HasMoreNodes,
    ImmutableArray<CurveGridSlabNodeSlice> Nodes);

/// <summary>
/// Typed HTTP endpoints over <see cref="CurveGridSlabStore"/> enforcing session auth, D282 RLS,
/// D238 idempotency, D375 commit-certified historical cutoffs, and strictly bounded paged reads
/// (preventing unpaged 480k-point JSON payloads).
/// </summary>
public static class CurveGridSlabRoutes
{
    public const int MaximumGridRequestBytes = 6 * 1024 * 1024;
    public const int MaximumSlabRequestBytes = 12 * 1024 * 1024;
    public const int MaxHeaderPageLimit = 200;
    public const int MaxHeaderPageOffset = 100_000;
    public const int MaxSliceNodes = 256;
    public const int MaxSlicePoints = 4096;
    private const int MaxTopologyBytes = 4 * 1024 * 1024;
    private const int MaxDecodedSlabBytes = 9 * 1024 * 1024;

    public static bool TryGetLargeBodyLimit(string method, string path, out long limit)
    {
        if (HttpMethods.IsPost(method))
        {
            if (path.Equals("/api/market-data/curve-grids", StringComparison.Ordinal)
                || path.Equals("/examples/exchange/api/market-data/curve-grids", StringComparison.Ordinal))
            {
                limit = MaximumGridRequestBytes;
                return true;
            }
            if (path.Equals("/api/market-data/curve-grid-slabs", StringComparison.Ordinal)
                || path.Equals("/examples/exchange/api/market-data/curve-grid-slabs", StringComparison.Ordinal))
            {
                limit = MaximumSlabRequestBytes;
                return true;
            }
        }
        limit = 0;
        return false;
    }

    public static void MapCurveGridSlabs(
        this RouteGroupBuilder api,
        PreviewDatabase database,
        CustomCurveOperation operation)
    {
        api.MapPost("/market-data/curve-grids", (HttpContext context, DefineCurveGridRequest request) =>
            operation(context, "PublishMarketData", null,
                async (connection, _, ct) =>
                {
                    context.Items["curve_grid_write_attempted"] = true;
                    if (request is null
                        || request.DefinitionRevisionId == Guid.Empty
                        || request.GridId == Guid.Empty
                        || string.IsNullOrWhiteSpace(request.Code)
                        || string.IsNullOrWhiteSpace(request.QuoteCode))
                        throw new MarketDataException("curve_grid_input", Refusal("curve_grid_input"));

                    var topologyBytes = DecodeBase64(request.TopologyBase64, MaxTopologyBytes, "curve_grid_topology",
                        "Supply a valid non-empty base64-encoded curve grid topology payload within the allowed size limit.");
                    var expectedHash = ParseRequiredSha256(request.LayoutSha256, "curve_grid_topology");
                    var actualHash = CurveGridSlabCodec.ComputeGridLayoutHash(topologyBytes);
                    RequireMatchingDigest(expectedHash, actualHash, "curve_grid_topology",
                        "The supplied layout SHA-256 digest does not match the decoded topology payload.");

                    var store = new CurveGridSlabStore(database.Manifest.CatalogId);
                    var receipt = await store.DefineGrid(
                        connection,
                        request.DefinitionRevisionId,
                        request.GridId,
                        request.Code,
                        request.QuoteCode,
                        request.NodeCount,
                        request.TenorCount,
                        topologyBytes,
                        ct);

                    return Results.Ok(new
                    {
                        catalogId = receipt.CatalogId,
                        definitionRevisionId = receipt.DefinitionRevisionId,
                        gridId = receipt.GridId,
                        code = receipt.Code,
                        layoutSha256 = Convert.ToHexStringLower(receipt.LayoutSha256.AsSpan()),
                        created = receipt.Created
                    });
                }));

        api.MapGet("/market-data/curve-grids/{gridId:guid}", (HttpContext context, Guid gridId) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "curve_grid_read_input", "snapshotId"),
                async (connection, _, ct) =>
                {
                    if (gridId == Guid.Empty)
                        throw new MarketDataException("curve_grid_read_input", "Supply an explicit non-empty curve grid identifier.");
                    var store = new CurveGridSlabStore(database.Manifest.CatalogId);
                    var grid = await store.ReadGrid(connection, gridId, ct);
                    if (grid is null)
                        throw new MarketDataException("curve_grid_missing", Refusal("curve_grid_missing"));

                    return Results.Ok(new
                    {
                        catalogId = grid.CatalogId,
                        definitionRevisionId = grid.DefinitionRevisionId,
                        gridId = grid.GridId,
                        code = grid.Code,
                        referenceCatalogId = grid.ReferenceCatalogId,
                        referenceRevisionId = grid.ReferenceRevisionId,
                        quoteCode = grid.QuoteCode,
                        nodeCount = grid.NodeCount,
                        tenorCount = grid.TenorCount,
                        pointCount = (long)grid.NodeCount * grid.TenorCount,
                        topologyFormat = grid.TopologyFormat,
                        layoutSha256 = Convert.ToHexStringLower(grid.LayoutSha256.AsSpan()),
                        topologyByteLength = grid.TopologyPayload.Length,
                        actorId = grid.ActorId,
                        recordedAt = grid.RecordedAt
                    });
                }));

        api.MapPost("/market-data/curve-grid-slabs", (HttpContext context, PublishCurveGridSlabRequest request) =>
            operation(context, "PublishMarketData", null,
                async (connection, _, ct) =>
                {
                    context.Items["curve_grid_write_attempted"] = true;
                    if (request is null
                        || request.SlabId == Guid.Empty
                        || request.GridId == Guid.Empty
                        || string.IsNullOrWhiteSpace(request.SourceCode)
                        || string.IsNullOrWhiteSpace(request.SourceEventId)
                        || string.IsNullOrWhiteSpace(request.SourceRevisionId)
                        || string.IsNullOrWhiteSpace(request.PublicationState))
                        throw new MarketDataException("curve_grid_slab_input", Refusal("curve_grid_slab_input"));

                    var businessDate = ParseRequiredDate(request.BusinessDate, "curve_grid_slab_input");
                    var role = ParseRequiredRole(request.Role, "curve_grid_slab_input");
                    var observedAt = ReferenceLookups.ParseExplicitUtcInstant(request.ObservedAt, "curve_grid_slab_input");
                    var receivedAt = ReferenceLookups.ParseExplicitUtcInstant(request.ReceivedAt, "curve_grid_slab_input");
                    var payloadBytes = DecodeBase64(request.PayloadBase64, MaxDecodedSlabBytes, "curve_grid_slab_payload",
                        "Supply a valid non-empty base64-encoded curve-grid slab payload within the allowed size limit.");
                    var expectedSha = ParseRequiredSha256(request.PayloadSha256, "curve_grid_slab_payload");
                    var actualSha = CurveGridSlabCodec.ComputeSha256(payloadBytes);
                    RequireMatchingDigest(expectedSha, actualSha, "curve_grid_slab_payload",
                        "The supplied payload SHA-256 digest does not match the decoded slab payload.");

                    // Delegate grid existence, dimension, and layout-hash enforcement directly to PostgreSQL
                    // SECURITY DEFINER market_data.publish_curve_grid_slab so a caller holding PublishMarketData
                    // does not require market ReadMarketData to publish a slab.
                    var store = new CurveGridSlabStore(database.Manifest.CatalogId);
                    var receipt = await store.PublishSlab(
                        connection,
                        businessDate,
                        request.SlabId,
                        request.GridId,
                        request.SourceCode,
                        request.SourceEventId,
                        request.SourceRevisionId,
                        role,
                        request.PublicationState,
                        observedAt,
                        receivedAt,
                        request.CorrectsSlabId,
                        payloadBytes,
                        ct);

                    return Results.Ok(new
                    {
                        slabId = receipt.SlabId,
                        publicationOrder = receipt.PublicationOrder,
                        payloadSha256 = Convert.ToHexStringLower(receipt.PayloadSha256.AsSpan()),
                        replayed = receipt.Replayed
                    });
                }));

        api.MapGet("/market-data/curve-grid-slabs/headers", (Func<HttpContext, Task<IResult>>)((HttpContext context) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "curve_grid_read_input",
                    "snapshotId", "gridId", "fromDate", "toDate", "role", "knownAt", "limit", "offset"),
                async (connection, pin, ct) =>
                {
                    var q = context.Request.Query;
                    var gridId = ParseRequiredGuid(SingleParam(q, "gridId", "curve_grid_read_input"), "curve_grid_read_input");
                    var fromDate = ParseRequiredDate(SingleParam(q, "fromDate", "curve_grid_read_input"), "curve_grid_read_input");
                    var toDate = ParseRequiredDate(SingleParam(q, "toDate", "curve_grid_read_input"), "curve_grid_read_input");
                    if (fromDate > toDate)
                        throw new MarketDataException("curve_grid_read_input", "The start date must be on or before the end date.");
                    var role = ParseRequiredRole(SingleParam(q, "role", "curve_grid_read_input"), "curve_grid_read_input");
                    var limit = ParseBoundedInt(SingleParam(q, "limit", "curve_grid_read_input"), 50, 1, MaxHeaderPageLimit, "curve_grid_read_input",
                        $"Choose a header page limit from 1 to {MaxHeaderPageLimit}.");
                    var offset = ParseBoundedInt(SingleParam(q, "offset", "curve_grid_read_input"), 0, 0, MaxHeaderPageOffset, "curve_grid_read_input",
                        $"Choose a header page offset from 0 to {MaxHeaderPageOffset}.");

                    var knownAtRaw = SingleParam(q, "knownAt", "curve_grid_read_input");
                    DateTimeOffset effectiveCutoff;
                    string knowledgeMode;
                    if (knownAtRaw is not null)
                    {
                        var parsed = ReferenceLookups.ParseExplicitUtcInstant(knownAtRaw, "curve_grid_read_input");
                        var dbNow = await CurveGridSlabStore.ReadDatabaseClock(connection, ct);
                        if (parsed > dbNow)
                            throw new MarketDataException("curve_grid_read_input", "The historical knowledge cutoff cannot be in the future.");
                        if (pin.Context is { KnownAt: { } pinnedKnownAt } && parsed > SchedulePreview.ParseAt(pinnedKnownAt))
                            throw new MarketDataException("curve_grid_denied", Refusal("curve_grid_denied"));
                        if (pin.Context is null)
                        {
                            // Bind transaction-local D375 market cut so PostgreSQL visible_market_revisions() and
                            // visible_curve_grid_slabs() enforce revision and slab knowledge cutoffs in working mode.
                            await using var bindCut = ScheduleStore.Command(connection,
                                "SELECT security.use_market_context($1, security.resolve_operation_context($1, $2, $3))",
                                database.Manifest.CatalogId, toDate, parsed);
                            await bindCut.ExecuteNonQueryAsync(ct);
                        }
                        effectiveCutoff = parsed;
                        knowledgeMode = "historical_cutoff";
                    }
                    else if (pin.Context is { KnownAt: { } pinnedKnownAt })
                    {
                        effectiveCutoff = SchedulePreview.ParseAt(pinnedKnownAt);
                        knowledgeMode = "retained_context";
                    }
                    else
                    {
                        effectiveCutoff = await CurveGridSlabStore.ReadDatabaseClock(connection, ct);
                        knowledgeMode = "current";
                    }

                    var store = new CurveGridSlabStore(database.Manifest.CatalogId);
                    var allHeaders = await store.ReadSlabHeadersInRange(
                        connection, gridId, fromDate, toDate, role, effectiveCutoff, ct);

                    var page = allHeaders.Skip(offset).Take(limit).ToArray();
                    var hasMore = offset + page.Length < allHeaders.Length;

                    return Results.Ok(new
                    {
                        gridId,
                        fromDate = fromDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        toDate = toDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        role,
                        knowledgeMode,
                        knownAt = effectiveCutoff,
                        totalCount = allHeaders.Length,
                        limit,
                        offset,
                        hasMore,
                        items = page.Select(FormatHeader).ToArray()
                    });
                })));

        api.MapGet("/market-data/curve-grid-slabs/{slabId:guid}", (HttpContext context, Guid slabId) =>
            operation(context, "ReadMarketData",
                SnapshotWithAllowedKeys(context.Request.Query, "curve_grid_read_input",
                    "snapshotId", "businessDate", "knownAt", "nodeStart", "nodeCount"),
                async (connection, pin, ct) =>
                {
                    if (slabId == Guid.Empty)
                        throw new MarketDataException("curve_grid_read_input", "Supply an explicit non-empty curve-grid slab identifier.");

                    var q = context.Request.Query;
                    var businessDate = ParseRequiredDate(SingleParam(q, "businessDate", "curve_grid_read_input"), "curve_grid_read_input");
                    var sliceRange = ParseOptionalSliceRange(
                        SingleParam(q, "nodeStart", "curve_grid_read_input"),
                        SingleParam(q, "nodeCount", "curve_grid_read_input"));

                    DateTimeOffset? explicitCutoff = null;
                    var knownAtRaw = SingleParam(q, "knownAt", "curve_grid_read_input");
                    if (knownAtRaw is not null)
                    {
                        var parsed = ReferenceLookups.ParseExplicitUtcInstant(knownAtRaw, "curve_grid_read_input");
                        var dbNow = await CurveGridSlabStore.ReadDatabaseClock(connection, ct);
                        if (parsed > dbNow)
                            throw new MarketDataException("curve_grid_read_input", "The historical knowledge cutoff cannot be in the future.");
                        if (pin.Context is { KnownAt: { } pinnedKnownAt } && parsed > SchedulePreview.ParseAt(pinnedKnownAt))
                            throw new MarketDataException("curve_grid_denied", Refusal("curve_grid_denied"));
                        if (pin.Context is null)
                        {
                            await using var bindCut = ScheduleStore.Command(connection,
                                "SELECT security.use_market_context($1, security.resolve_operation_context($1, $2, $3))",
                                database.Manifest.CatalogId, businessDate, parsed);
                            await bindCut.ExecuteNonQueryAsync(ct);
                        }
                        explicitCutoff = parsed;
                    }
                    else if (pin.Context is { KnownAt: { } pinnedKnownAt })
                    {
                        explicitCutoff = SchedulePreview.ParseAt(pinnedKnownAt);
                    }

                    var store = new CurveGridSlabStore(database.Manifest.CatalogId);
                    var record = await store.ReadSlabById(
                        connection,
                        businessDate,
                        slabId,
                        explicitCutoff,
                        includePoints: sliceRange is not null,
                        ct);
                    if (record is null)
                        throw new MarketDataException("curve_grid_slab_missing", Refusal("curve_grid_slab_missing"));

                    var summary = record.Summary;
                    CurveGridSlabPointSlice? slice = sliceRange is { } range
                        ? BuildPointSlice(record.Slab!, range.NodeStart, range.NodeCount)
                        : null;

                    return Results.Ok(new
                    {
                        header = FormatHeader(record.Header),
                        summary = new
                        {
                            nodeCount = summary.NodeCount,
                            tenorCount = summary.TenorCount,
                            pointCount = summary.PointCount,
                            quotedCount = summary.QuotedCount,
                            missingCount = summary.MissingCount,
                            gridLayoutSha256 = Convert.ToHexStringLower(summary.GridHash.AsSpan()),
                            payloadByteLength = CurveGridSlabCodec.ExpectedPayloadLength(summary.NodeCount, summary.TenorCount)
                        },
                        slice
                    });
                }));
    }

    public static byte[] ParseRequiredSha256(string? hex, string code)
    {
        if (string.IsNullOrWhiteSpace(hex))
            throw new MarketDataException(code, "Supply an explicit 64-character hexadecimal SHA-256 digest.");
        var trimmed = hex.Trim();
        if (trimmed.Length != 64)
            throw new MarketDataException(code, "A SHA-256 digest must be exactly 64 hexadecimal characters.");
        try
        {
            return Convert.FromHexString(trimmed);
        }
        catch (FormatException)
        {
            throw new MarketDataException(code, "A SHA-256 digest must contain valid hexadecimal characters.");
        }
    }

    public static void RequireMatchingDigest(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string code, string message)
    {
        if (expected.Length != 32 || actual.Length != 32 || !CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new MarketDataException(code, message);
    }

    public static string ParseRequiredRole(string? role, string code = "curve_grid_read_input") =>
        role is "trader_mark" or "daily_settlement" or "final_contract_settlement"
            ? role
            : throw new MarketDataException(code,
                "Choose an explicit curve-grid observation role: trader mark, daily settlement, or final contract settlement.");

    public static (int NodeStart, int NodeCount)? ParseOptionalSliceRange(string? nodeStartRaw, string? nodeCountRaw)
    {
        if (string.IsNullOrWhiteSpace(nodeStartRaw) && string.IsNullOrWhiteSpace(nodeCountRaw))
            return null;
        if (string.IsNullOrWhiteSpace(nodeStartRaw) || string.IsNullOrWhiteSpace(nodeCountRaw))
            throw new MarketDataException("curve_grid_read_input",
                "Supply both the starting node index and node page size together to read a bounded point slice.");
        if (!int.TryParse(nodeStartRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
            || !int.TryParse(nodeCountRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            throw new MarketDataException("curve_grid_read_input",
                "Supply valid whole numbers for the starting node index and node page size.");
        return (start, count);
    }

    public static CurveGridSlabPointSlice BuildPointSlice(CurveGridSlab slab, int nodeStart, int nodeCount)
    {
        ArgumentNullException.ThrowIfNull(slab);
        if (nodeStart < 0 || nodeStart >= slab.NodeCount)
            throw new MarketDataException("curve_grid_read_input",
                $"Choose a starting node index from 0 to {slab.NodeCount - 1}.");
        if (nodeCount < 1 || nodeCount > MaxSliceNodes)
            throw new MarketDataException("curve_grid_read_input",
                $"Choose a node page size from 1 to {MaxSliceNodes}.");

        var returnedNodeCount = Math.Min(nodeCount, slab.NodeCount - nodeStart);
        var pointCount = (long)returnedNodeCount * slab.TenorCount;
        if (pointCount > MaxSlicePoints)
            throw new MarketDataException("curve_grid_read_input",
                $"Requested point slice ({pointCount} points) exceeds the {MaxSlicePoints}-point page limit. Request fewer nodes per page.");

        var nodes = ImmutableArray.CreateBuilder<CurveGridSlabNodeSlice>(returnedNodeCount);
        for (var n = nodeStart; n < nodeStart + returnedNodeCount; n++)
        {
            var values = ImmutableArray.CreateBuilder<string?>(slab.TenorCount);
            for (var t = 0; t < slab.TenorCount; t++)
            {
                values.Add(slab.TryGetExactDecimal(n, t, out var dec) ? dec.ToString() : null);
            }
            nodes.Add(new CurveGridSlabNodeSlice(n, values.MoveToImmutable()));
        }

        return new CurveGridSlabPointSlice(
            nodeStart,
            nodeCount,
            returnedNodeCount,
            slab.TenorCount,
            nodeStart + returnedNodeCount < slab.NodeCount,
            nodes.MoveToImmutable());
    }

    public static byte[] DecodeBase64(string? raw, int maxBytes, string code, string message)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new MarketDataException(code, message);
        var trimmed = raw.AsSpan().Trim();
        // Reject oversized base64 strings before allocating decoded byte[] buffers.
        var maxEncodedChars = ((long)(maxBytes + 2) / 3) * 4;
        if (trimmed.Length == 0 || trimmed.Length > maxEncodedChars)
            throw new MarketDataException(code, message);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(trimmed.ToString());
        }
        catch (FormatException)
        {
            throw new MarketDataException(code, message);
        }
        if (bytes.Length == 0 || bytes.Length > maxBytes)
            throw new MarketDataException(code, message);
        return bytes;
    }

    internal static string Refusal(string code) => code switch
    {
        "curve_grid_denied" => "Current market authority does not permit this curve-grid operation.",
        "curve_grid_missing" => "The selected curve grid is unavailable in this workspace context.",
        "curve_grid_slab_missing" => "The selected curve-grid slab is unavailable in this workspace context.",
        "curve_grid_conflict" => "A curve grid with this identifier or code already exists with different terms.",
        "curve_grid_slab_conflict" => "A curve-grid slab with this business key or identifier already exists with different contents.",
        "curve_grid_topology" => "Supply a valid non-empty curve-grid topology payload and matching SHA-256 layout digest.",
        "curve_grid_slab_payload" => "The curve-grid slab binary payload failed format, dimension, layout hash, or SHA-256 verification.",
        "curve_grid_slab_bounds" => "The curve-grid slab dimensions do not match the selected curve grid.",
        "curve_grid_slab_state" => "A preliminary curve-grid slab cannot supersede an already-published final slab.",
        "curve_grid_slab_correction" => "A slab correction must reference an existing slab for the same grid, source, event, role, and observation instant.",
        "curve_grid_partition_missing" => "No storage partition is provisioned for the selected curve-grid business date.",
        "curve_grid_historical" => "Return to working data to define curve grids or publish curve-grid slabs.",
        "curve_grid_read_input" => "Supply explicit curve-grid query coordinates within the stated page and date bounds.",
        "temporal_context" => "The selected historical knowledge cutoff is outside the catalog's certified coverage window.",
        _ => "Supply complete, valid curve-grid definitions, binary slab payloads, and explicit market coordinates."
    };

    private static object FormatHeader(CurveGridSlabHeader h) => new
    {
        slabId = h.SlabId,
        definitionRevisionId = h.DefinitionRevisionId,
        gridId = h.GridId,
        businessDate = h.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        sourceCode = h.SourceCode,
        sourceEventId = h.SourceEventId,
        sourceRevisionId = h.SourceRevisionId,
        role = h.Role,
        publicationState = h.PublicationState,
        observedAt = h.ObservedAt,
        receivedAt = h.ReceivedAt,
        correctsSlabId = h.CorrectsSlabId,
        publicationOrder = h.PublicationOrder,
        knownFrom = h.KnownFrom,
        payloadFormat = h.PayloadFormat,
        payloadSha256 = Convert.ToHexStringLower(h.PayloadSha256.AsSpan())
    };

    private static Guid? SnapshotWithAllowedKeys(IQueryCollection query, string code, params string[] allowedKeys)
    {
        foreach (var key in query.Keys)
        {
            if (!allowedKeys.Contains(key, StringComparer.Ordinal))
                throw new MarketDataException(code, "An unrecognized filter parameter was supplied for this curve-grid query.");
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

    private static DateOnly ParseRequiredDate(string? raw, string code) =>
        !string.IsNullOrWhiteSpace(raw)
        && DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value
            : throw new MarketDataException(code, "Supply an explicit calendar date in YYYY-MM-DD format.");

    private static int ParseBoundedInt(string? raw, int fallback, int min, int max, string code, string message)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw new MarketDataException(code, message);
        return value;
    }
}
