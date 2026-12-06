using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Power;
using OpenEtrm.Shared.Numerics;

namespace OpenEtrm.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoTouClassRequest(
    Guid RequestId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string IsoMarketCode,
    string TouClassCode,
    string DisplayName,
    Guid TouProductId,
    int TouProductVersion,
    string TouSelection);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoNetworkModelRequest(
    Guid RequestId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string IsoMarketCode,
    string ModelCode,
    string EffectiveFrom,
    string? EffectiveTo,
    string SourceCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoPricingNodeItem(
    string ExternalNodeId,
    string NodeCode,
    string DisplayName,
    string NodeKind,
    string? SettlementPointType,
    Guid? ParentZoneNodeId,
    string ActiveFrom,
    string? ActiveTo);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoPricingNodesRequest(
    Guid RequestId,
    Guid NetworkModelId,
    SaveIsoPricingNodeItem[] Nodes);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoNodeRemapSplitInput(
    Guid ToNodeId,
    long WeightNumerator,
    long WeightDenominator);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecordIsoNodeRemapRequest(
    Guid RequestId,
    Guid FromNodeId,
    string EffectiveDate,
    string Reason,
    IsoNodeRemapSplitInput[] Splits);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResolveIsoNodeRemapRequest(
    string IsoMarketCode,
    Guid NodeId,
    string AsOfDate,
    Guid? SnapshotId = null,
    Guid? ReferenceCatalogId = null,
    Guid? ReferenceRevisionId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoNodeLocationLinkRequest(
    Guid RequestId,
    Guid NodeId,
    Guid? ReferenceCatalogId,
    Guid? ReferenceRevisionId,
    string LocationCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoComponentSourceRequest(
    Guid RequestId,
    Guid NodeId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string Provider,
    string Dataset,
    string Market,
    int IntervalMinutes,
    string SeriesRole);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoComponentLmpRowInput(
    string StartsAtUtc,
    string EndsAtUtc,
    string? TotalLmp,
    string? EnergyComponent,
    string? CongestionComponent,
    string? LossComponent,
    string? SettlementPointPrice,
    int ProviderRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImportIsoComponentLmpRequest(
    Guid RequestId,
    Guid SourceId,
    string ProvenanceKind,
    string? DocumentSha256 = null,
    IsoComponentLmpRowInput[]? Rows = null,
    string? FileFormat = null,
    string? FileContent = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ComputeIsoLmpSpreadRequest(
    Guid SourceNodeSourceId,
    Guid SinkNodeSourceId,
    string? FromUtc = null,
    string? ToUtc = null,
    bool AggregateToHourly = false,
    Guid? SnapshotId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveIsoAuctionRequest(
    Guid RequestId,
    Guid? IsoReferenceCatalogId,
    Guid? IsoReferenceRevisionId,
    string IsoMarketCode,
    string AuctionKind,
    string AuctionCode,
    int RoundNumber,
    string DeliveryFrom,
    string DeliveryTo,
    string ClearingKnownAtUtc,
    string Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IsoAuctionClearingPriceRowInput(
    string TouClassCode,
    string RightType,
    Guid? NodeId,
    Guid? SourceNodeId,
    Guid? SinkNodeId,
    string ClearingPrice,
    string PriceUnitBasis,
    string CurrencyCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ImportIsoAuctionClearingPricesRequest(
    Guid RequestId,
    Guid AuctionId,
    string ProvenanceKind,
    string? DocumentSha256 = null,
    IsoAuctionClearingPriceRowInput[]? Rows = null,
    string? FileFormat = null,
    string? FileContent = null,
    Guid? NetworkModelId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalizeIsoAuctionMarkRequest(
    Guid AuctionId,
    string TouClassCode,
    string RightType,
    Guid? NodeId = null,
    Guid? SourceNodeId = null,
    Guid? SinkNodeId = null,
    string? MwQuantity = null,
    string? AsOfOperatingDate = null,
    Guid? SnapshotId = null);

internal sealed class IsoTopologyStore(PreviewDatabase database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Refusal(string code) => code switch
    {
        "iso_denied" => "This ISO market data operation requires current authorization and an editable working context.",
        "iso_request_conflict" => "This request identity was already used for different ISO market inputs. Retry the unchanged original request or use a new request identity.",
        "iso_market_missing" => "The selected ISO market contract does not exist in the pinned sealed reference revision.",
        "iso_tou_class_input" => "Supply valid ISO market, TOU class code, display name, published TOU product version and selection.",
        "iso_tou_product_clock_mismatch" => "Select a published TOU product version whose sealed clock matches the ISO market's pinned clock.",
        "iso_tou_class_conflict" => "A different TOU class binding already exists for this ISO market and TOU class code.",
        "iso_network_model_input" => "Supply valid ISO market, model code, effective dates and reference source.",
        "iso_network_model_target" => "Select a sealed ISO market contract and source code from the pinned reference revision.",
        "iso_network_model_missing" => "The selected ISO network model was not found in the active catalog.",
        "iso_network_model_conflict" => "A different network model definition already exists for this ISO market and model code.",
        "iso_pricing_node_input" => "Supply 1 to 500 pricing nodes with valid external IDs, codes, display names, kinds and active dates inside the network model window.",
        "iso_pricing_node_conflict" => "A different pricing node definition already exists for this network model and external node ID.",
        "iso_node_missing" => "The selected ISO pricing node was not found in this ISO market.",
        "iso_remap_input" => "Supply a source node, effective date, reason and 1 to 64 positive rational target splits.",
        "iso_remap_weights" => "Node remap split weights must sum exactly to 1 using positive rational ratios.",
        "iso_remap_duplicate_target" => "A node remap group cannot target the same successor node more than once.",
        "iso_remap_target_missing" => "Every remap target node must exist in the same ISO market as the retired node.",
        "iso_remap_conflict" => "A different remap split group already exists for this node and effective date.",
        "iso_remap_cycle" => "Node remaps must remain acyclic and within the maximum chain depth.",
        "iso_location_link_input" => "Supply an operational pricing node and an exact sealed reference location.",
        "iso_location_missing" => "The selected reference location does not exist in the pinned sealed reference revision.",
        "iso_source_input" => "Supply a pricing node, provider, dataset, market, native interval minutes and series role.",
        "iso_source_cadence_mismatch" => "The source market, interval minutes and series role must match the sealed ISO market contract.",
        "iso_source_missing" => "The selected multi-component LMP source is not visible in the current context.",
        "iso_source_conflict" => "A different component source definition already exists for this node, dataset, market and role.",
        "iso_lmp_input" => "Supply a valid component LMP source, provenance, 64-character SHA-256 digest and 1 to 5,000 aligned intervals.",
        "iso_lmp_file" => "Upload a valid UTF-8 CSV or JSON multi-component LMP file up to 1 MB with explicit UTC intervals and revisions.",
        "iso_lmp_interval" => "Every LMP row must align to the source's exact native interval boundary and carry a positive revision number.",
        "iso_lmp_duplicate_interval" => "A single LMP batch cannot contain duplicate interval start timestamps.",
        "iso_lmp_structure_mismatch" => "Supply either all four decomposed LMP components or settlement point price only, matching the ISO market contract.",
        "iso_lmp_component_mismatch" => "The four LMP components violate the ISO market's signed energy, congestion and loss sum identity.",
        "iso_lmp_revision_conflict" => "A different price already exists for this interval, measure and provider revision. Submit a higher provider revision to restate it.",
        "iso_lmp_incomplete_hour" => "Subhourly-to-hourly aggregation requires every native subhourly interval inside each operating hour.",
        "iso_lmp_window_limit" => "The selected time window exceeds the 5,000-interval limit for spread calculation. Narrow the window and retry.",
        "iso_auction_input" => "Supply valid ISO market, auction kind, code, round number, ordered delivery window, UTC clearing instant and status.",
        "iso_auction_missing" => "The selected ISO auction is not visible in the current context.",
        "iso_auction_conflict" => "A different auction definition already exists for this ISO market, auction code and round number.",
        "iso_auction_not_cleared" => "Clearing prices can only be imported for cleared or finalized auctions.",
        "iso_auction_duplicate_row" => "An auction clearing batch cannot repeat the same TOU class, right type and node or path.",
        "iso_auction_mark_input" => "Supply valid TOU class, right type, node or path selection, clearing price, price unit basis and currency.",
        "iso_auction_file" => "Upload a valid UTF-8 CSV or JSON auction clearing file up to 1 MB with explicit unit basis and currency.",
        "iso_option_unsupported" => "The selected ISO market does not admit FTR/CRR option clearing prices.",
        "iso_currency_mismatch" => "Clearing price currency must match the ISO market's sealed settlement currency.",
        "iso_calendar_coverage" => "The ISO market's sealed holiday calendar does not cover the full auction delivery window.",
        "iso_page_input" => "Choose a bounded page size from 1 to 200 and an offset from 0 to 100,000.",
        _ => "The ISO market operation was refused by the market contract, data validation, or authority rules."
    };

    public async Task<JsonElement> ReadTopology(
        NpgsqlConnection connection,
        Guid? referenceCatalogId,
        Guid? referenceRevisionId,
        string? isoFilter,
        Guid? modelFilter,
        string? kindFilter,
        string? searchText,
        int limit,
        int offset,
        CancellationToken ct,
        Guid? nodeIdFilter = null,
        PinnedContext? pin = null)
    {
        var (refCat, refRev) = await ResolveReadReference(connection, referenceCatalogId, referenceRevisionId, pin, ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT market_data.iso_read_topology($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(refCat);
        cmd.Parameters.AddWithValue(refRev);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)NullIfEmpty(isoFilter) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)modelFilter ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)NullIfEmpty(kindFilter) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.AddWithValue(searchText ?? "");
        cmd.Parameters.AddWithValue(limit);
        cmd.Parameters.AddWithValue(offset);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)nodeIdFilter ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        return ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ReadComponentPrices(
        NpgsqlConnection connection,
        Guid sourceId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        int limit,
        int offset,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT market_data.iso_read_component_prices($1,$2,$3,$4,$5,$6)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(sourceId);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)fromUtc ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)toUtc ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        cmd.Parameters.AddWithValue(limit);
        cmd.Parameters.AddWithValue(offset);
        return ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public async Task<JsonElement> ReadAuctionClearingPrices(
        NpgsqlConnection connection,
        Guid auctionId,
        string? touClass,
        string? rightType,
        int limit,
        int offset,
        CancellationToken ct,
        Guid[]? nodeFilter = null,
        Guid? sourceNodeFilter = null,
        Guid? sinkNodeFilter = null)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT market_data.iso_read_auction_clearing_prices($1,$2,$3,$4,$5,$6,$7,$8,$9)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(auctionId);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)NullIfEmpty(touClass) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)NullIfEmpty(rightType) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        cmd.Parameters.AddWithValue(limit);
        cmd.Parameters.AddWithValue(offset);
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)nodeFilter ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)sourceNodeFilter ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)sinkNodeFilter ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
        return ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    public Task<JsonElement> SaveTouClass(NpgsqlConnection connection, SaveIsoTouClassRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new MarketDataException("iso_tou_class_input", "Supply a non-empty request ID.");
        var (refCat, refRev) = ResolveWriteReference(req.IsoReferenceCatalogId, req.IsoReferenceRevisionId, "iso_tou_class_input");
        var payload = new
        {
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = req.IsoMarketCode,
            touClassCode = req.TouClassCode,
            displayName = req.DisplayName,
            touProductId = req.TouProductId,
            touProductVersion = req.TouProductVersion,
            touSelection = req.TouSelection,
        };
        return CallJsonFunction(connection, "market_data.iso_save_tou_class", req.RequestId, payload, ct);
    }

    public Task<JsonElement> SaveNetworkModel(NpgsqlConnection connection, SaveIsoNetworkModelRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new MarketDataException("iso_network_model_input", "Supply a non-empty request ID.");
        var (refCat, refRev) = ResolveWriteReference(req.IsoReferenceCatalogId, req.IsoReferenceRevisionId, "iso_network_model_input");
        var payload = new
        {
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = req.IsoMarketCode,
            modelCode = req.ModelCode,
            effectiveFrom = req.EffectiveFrom,
            effectiveTo = NullIfEmpty(req.EffectiveTo),
            sourceCode = req.SourceCode,
        };
        return CallJsonFunction(connection, "market_data.iso_save_network_model", req.RequestId, payload, ct);
    }

    public Task<JsonElement> SavePricingNodes(NpgsqlConnection connection, SaveIsoPricingNodesRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty || req.Nodes is null || req.Nodes.Length is 0 or > 500)
            throw new MarketDataException("iso_pricing_node_input", "Supply a non-empty request ID and 1 to 500 pricing nodes.");
        var payload = new
        {
            networkModelId = req.NetworkModelId,
            nodes = req.Nodes.Select(n => new
            {
                externalNodeId = n.ExternalNodeId,
                nodeCode = n.NodeCode,
                displayName = n.DisplayName,
                nodeKind = n.NodeKind,
                settlementPointType = NullIfEmpty(n.SettlementPointType),
                parentZoneNodeId = n.ParentZoneNodeId,
                activeFrom = n.ActiveFrom,
                activeTo = NullIfEmpty(n.ActiveTo),
            }).ToArray(),
        };
        return CallJsonFunction(connection, "market_data.iso_save_pricing_nodes", req.RequestId, payload, ct);
    }

    public Task<JsonElement> RecordNodeRemap(NpgsqlConnection connection, RecordIsoNodeRemapRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty || req.Splits is null || req.Splits.Length is 0 or > 64)
            throw new MarketDataException("iso_remap_input", "Supply a non-empty request ID and 1 to 64 remap splits.");
        var payload = new
        {
            fromNodeId = req.FromNodeId,
            effectiveDate = req.EffectiveDate,
            reason = req.Reason,
            splits = req.Splits.Select(s => new
            {
                toNodeId = s.ToNodeId,
                weightNumerator = s.WeightNumerator,
                weightDenominator = s.WeightDenominator,
            }).ToArray(),
        };
        return CallJsonFunction(connection, "market_data.iso_record_node_remap_group", req.RequestId, payload, ct);
    }

    public async Task<object> ResolveNodeRemap(
        NpgsqlConnection connection,
        ResolveIsoNodeRemapRequest req,
        CancellationToken ct,
        PinnedContext? pin = null)
    {
        if (string.IsNullOrWhiteSpace(req.IsoMarketCode) || req.NodeId == Guid.Empty)
            throw new MarketDataException("iso_remap_input", "Supply an ISO market and pricing node.");
        if (!DateOnly.TryParseExact(req.AsOfDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var asOf))
            throw new MarketDataException("iso_remap_input", "Supply an explicit YYYY-MM-DD as-of date.");

        var topology = await ReadTopology(connection, req.ReferenceCatalogId, req.ReferenceRevisionId,
            req.IsoMarketCode, null, null, "", 1, 0, ct, nodeIdFilter: req.NodeId, pin: pin);
        var nodeRows = topology.GetProperty("nodesPage").GetProperty("rows");
        if (nodeRows.GetArrayLength() == 0)
            throw new MarketDataException("iso_node_missing", "The selected ISO pricing node was not found in this ISO market.");

        var nodeMeta = new Dictionary<Guid, (string Code, string Name)>
        {
            [req.NodeId] = (nodeRows[0].GetProperty("nodeCode").GetString()!, nodeRows[0].GetProperty("displayName").GetString()!),
        };
        var remaps = new List<IsoNodeRemap>();
        foreach (var r in topology.GetProperty("remaps").EnumerateArray())
        {
            var fromId = r.GetProperty("fromNodeId").GetGuid();
            var toId = r.GetProperty("toNodeId").GetGuid();
            nodeMeta[fromId] = (r.GetProperty("fromNodeCode").GetString()!, r.GetProperty("fromDisplayName").GetString()!);
            nodeMeta[toId] = (r.GetProperty("toNodeCode").GetString()!, r.GetProperty("toDisplayName").GetString()!);
            remaps.Add(new IsoNodeRemap(
                r.GetProperty("id").GetGuid(),
                r.GetProperty("isoMarketCode").GetString()!,
                r.GetProperty("remapGroupId").GetGuid(),
                fromId,
                toId,
                new ExactRatio(r.GetProperty("weightNumerator").GetInt64(), r.GetProperty("weightDenominator").GetInt64()),
                DateOnly.ParseExact(r.GetProperty("effectiveDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                r.GetProperty("reason").GetString()!));
        }

        var resolved = IsoNodeRemapResolver.Resolve(req.NodeId, asOf, remaps);
        return new
        {
            isoMarketCode = req.IsoMarketCode,
            sourceNodeId = req.NodeId,
            asOfDate = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            targets = resolved.Select(t => new
            {
                nodeId = t.NodeId,
                nodeCode = nodeMeta.TryGetValue(t.NodeId, out var meta) ? meta.Code : null,
                displayName = nodeMeta.TryGetValue(t.NodeId, out var meta2) ? meta2.Name : null,
                weightNumerator = t.Weight.Numerator.ToString(CultureInfo.InvariantCulture),
                weightDenominator = t.Weight.Denominator.ToString(CultureInfo.InvariantCulture),
                weightFraction = $"{t.Weight.Numerator}/{t.Weight.Denominator}",
            }).ToArray(),
        };
    }

    public Task<JsonElement> SaveNodeLocationLink(NpgsqlConnection connection, SaveIsoNodeLocationLinkRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new MarketDataException("iso_location_link_input", "Supply a non-empty request ID.");
        var (refCat, refRev) = ResolveWriteReference(req.ReferenceCatalogId, req.ReferenceRevisionId, "iso_location_link_input");
        var payload = new
        {
            nodeId = req.NodeId,
            referenceCatalogId = refCat,
            referenceRevisionId = refRev,
            locationCode = req.LocationCode,
        };
        return CallJsonFunction(connection, "market_data.iso_save_node_location_link", req.RequestId, payload, ct);
    }

    public Task<JsonElement> SaveComponentSource(NpgsqlConnection connection, SaveIsoComponentSourceRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new MarketDataException("iso_source_input", "Supply a non-empty request ID.");
        var (refCat, refRev) = ResolveWriteReference(req.IsoReferenceCatalogId, req.IsoReferenceRevisionId, "iso_source_input");
        var payload = new
        {
            nodeId = req.NodeId,
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            provider = req.Provider,
            dataset = req.Dataset,
            market = req.Market,
            intervalMinutes = req.IntervalMinutes,
            seriesRole = req.SeriesRole,
        };
        return CallJsonFunction(connection, "power_data.iso_save_component_source", req.RequestId, payload, ct);
    }

    public async Task<JsonElement> ImportComponentLmps(NpgsqlConnection connection, ImportIsoComponentLmpRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty || req.SourceId == Guid.Empty)
            throw new MarketDataException("iso_lmp_input", "Supply exact request and source identities.");
        var hasFile = !string.IsNullOrWhiteSpace(req.FileFormat) || !string.IsNullOrWhiteSpace(req.FileContent);
        var hasRows = req.Rows is { Length: > 0 };
        if (hasFile == hasRows)
            throw new MarketDataException("iso_lmp_input", "Supply either a CSV/JSON file upload or structured interval rows, not both.");

        string docSha;
        object[] rowPayloads;
        if (hasFile)
        {
            var (sourceMeta, contract, _, _) = await LoadSourceAndContract(connection, req.SourceId, ct);
            var priceUnit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));
            var parsed = IsoIntakeParsers.ParseComponentLmpFile(
                req.FileFormat ?? "", req.FileContent ?? "", contract, sourceMeta.IntervalMinutes, priceUnit);
            if (!string.IsNullOrWhiteSpace(req.DocumentSha256) &&
                !string.Equals(req.DocumentSha256.Trim(), parsed.DocumentSha256, StringComparison.Ordinal))
                throw new MarketDataException("iso_lmp_input", "The supplied SHA-256 digest does not match the uploaded file content.");
            docSha = parsed.DocumentSha256;
            rowPayloads = parsed.Rows.Select(r => (object)new
            {
                startsAtUtc = r.Start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
                endsAtUtc = r.End.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
                totalLmp = r.TotalLmp?.Value.ToString(),
                energyComponent = r.EnergyComponent?.Value.ToString(),
                congestionComponent = r.CongestionComponent?.Value.ToString(),
                lossComponent = r.MarginalLossComponent?.Value.ToString(),
                settlementPointPrice = r.SettlementPointPrice?.Value.ToString(),
                providerRevision = r.ProviderRevision
                    ?? throw new MarketDataException("iso_lmp_interval", "Supply an explicit positive integer provider revision on every row."),
            }).ToArray();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.DocumentSha256))
                throw new MarketDataException("iso_lmp_input", "Supply an explicit 64-character lowercase SHA-256 digest for structured LMP rows.");
            docSha = req.DocumentSha256;
            rowPayloads = req.Rows!.Select(r => (object)new
            {
                startsAtUtc = r.StartsAtUtc,
                endsAtUtc = r.EndsAtUtc,
                totalLmp = NullIfEmpty(r.TotalLmp),
                energyComponent = NullIfEmpty(r.EnergyComponent),
                congestionComponent = NullIfEmpty(r.CongestionComponent),
                lossComponent = NullIfEmpty(r.LossComponent),
                settlementPointPrice = NullIfEmpty(r.SettlementPointPrice),
                providerRevision = r.ProviderRevision,
            }).ToArray();
        }

        var payload = new
        {
            sourceId = req.SourceId,
            provenanceKind = req.ProvenanceKind,
            documentSha256 = docSha,
            rows = rowPayloads,
        };
        return await CallJsonFunction(connection, "power_data.iso_record_component_lmp_batch", req.RequestId, payload, ct);
    }

    public async Task<object> ComputePathSpread(NpgsqlConnection connection, ComputeIsoLmpSpreadRequest req, CancellationToken ct)
    {
        if (req.SourceNodeSourceId == Guid.Empty || req.SinkNodeSourceId == Guid.Empty)
            throw new MarketDataException("iso_lmp_input", "Select both source-node and sink-node component LMP sources.");
        DateTimeOffset? fromUtc = ParseOptionalUtc(req.FromUtc, "iso_lmp_input");
        DateTimeOffset? toUtc = ParseOptionalUtc(req.ToUtc, "iso_lmp_input");

        var (srcMeta, contract, clock, _) = await LoadSourceAndContract(connection, req.SourceNodeSourceId, ct);
        var (snkMeta, snkContract, _, _) = await LoadSourceAndContract(connection, req.SinkNodeSourceId, ct);
        if (srcMeta.IsoMarketCode != snkMeta.IsoMarketCode || srcMeta.IntervalMinutes != snkMeta.IntervalMinutes
            || srcMeta.Market != snkMeta.Market || srcMeta.SeriesRole != snkMeta.SeriesRole
            || srcMeta.IsoReferenceCatalogId != snkMeta.IsoReferenceCatalogId || srcMeta.IsoReferenceRevisionId != snkMeta.IsoReferenceRevisionId)
            throw new MarketDataException("iso_lmp_input", "Source and sink LMP series must belong to the same ISO market, market session, series role, sealed reference revision and interval cadence.");

        var srcRead = await ReadComponentPrices(connection, req.SourceNodeSourceId, fromUtc, toUtc, 5000, 0, ct);
        var snkRead = await ReadComponentPrices(connection, req.SinkNodeSourceId, fromUtc, toUtc, 5000, 0, ct);
        if (srcRead.GetProperty("hasMore").GetBoolean() || snkRead.GetProperty("hasMore").GetBoolean())
            throw new MarketDataException("iso_lmp_window_limit", Refusal("iso_lmp_window_limit"));

        var unit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));
        var srcParsed = ParseComponentRows(srcRead.GetProperty("rows"), unit);
        var snkRows = ParseComponentRows(snkRead.GetProperty("rows"), unit);
        foreach (var row in srcParsed) IsoLmpValidator.ValidateInterval(contract, row, srcMeta.IntervalMinutes);
        foreach (var row in snkRows) IsoLmpValidator.ValidateInterval(snkContract, row, snkMeta.IntervalMinutes);
        var srcMap = srcParsed.ToDictionary(r => r.Start);

        var spreadMeasure = contract.FtrSettlementMeasure == IsoFtrSettlementMeasure.SettlementPointPrice
            ? IsoPriceMeasure.SettlementPointPrice
            : IsoPriceMeasure.CongestionComponent;

        if (req.AggregateToHourly && srcMeta.IntervalMinutes < 60)
        {
            var srcSeries = srcMap.Values.Select(r => ToSingleMeasure(r, spreadMeasure)).ToImmutableArray();
            var snkSeries = snkRows.Select(r => ToSingleMeasure(r, spreadMeasure)).ToImmutableArray();
            var srcHourly = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(contract, srcSeries, clock).ToDictionary(h => h.HourStart);
            var snkHourly = IsoLmpEvaluator.AggregateSubhourlyToHourlyMean(snkContract, snkSeries, clock);
            var negOne = ExactDecimal.Parse("-1");
            var hourlyPoints = new List<(DateTimeOffset Start, DateTimeOffset End, ExactUnitPrice SourcePrice, ExactUnitPrice SinkPrice, ExactUnitPrice Spread)>();
            foreach (var sh in snkHourly)
            {
                if (!srcHourly.TryGetValue(sh.HourStart, out var srch)) continue;
                var diff = sh.MeanPrice.Subtract(srch.MeanPrice);
                var spread = contract.CongestionPayoffSign == 1 ? diff : diff.Scale(negOne);
                hourlyPoints.Add((sh.HourStart, sh.HourEnd, srch.MeanPrice, sh.MeanPrice, spread));
            }
            return FormatSpreadResponse(contract, spreadMeasure, unit, 60, true, hourlyPoints);
        }

        var points = new List<(DateTimeOffset Start, DateTimeOffset End, ExactUnitPrice SourcePrice, ExactUnitPrice SinkPrice, ExactUnitPrice Spread)>();
        foreach (var snk in snkRows)
        {
            if (!srcMap.TryGetValue(snk.Start, out var src)) continue;
            var spread = IsoLmpEvaluator.ComputeSignedPathSpread(contract, src, snk);
            var srcVal = ExactUnitPrice.FromPrice(spreadMeasure == IsoPriceMeasure.SettlementPointPrice ? src.SettlementPointPrice! : src.CongestionComponent!);
            var snkVal = ExactUnitPrice.FromPrice(spreadMeasure == IsoPriceMeasure.SettlementPointPrice ? snk.SettlementPointPrice! : snk.CongestionComponent!);
            points.Add((snk.Start, snk.End, srcVal, snkVal, spread));
        }
        return FormatSpreadResponse(contract, spreadMeasure, unit, srcMeta.IntervalMinutes, false, points);
    }

    public Task<JsonElement> SaveAuction(NpgsqlConnection connection, SaveIsoAuctionRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty) throw new MarketDataException("iso_auction_input", "Supply a non-empty request ID.");
        var (refCat, refRev) = ResolveWriteReference(req.IsoReferenceCatalogId, req.IsoReferenceRevisionId, "iso_auction_input");
        var payload = new
        {
            isoReferenceCatalogId = refCat,
            isoReferenceRevisionId = refRev,
            isoMarketCode = req.IsoMarketCode,
            auctionKind = req.AuctionKind,
            auctionCode = req.AuctionCode,
            roundNumber = req.RoundNumber,
            deliveryFrom = req.DeliveryFrom,
            deliveryTo = req.DeliveryTo,
            clearingKnownAtUtc = req.ClearingKnownAtUtc,
            status = req.Status,
        };
        return CallJsonFunction(connection, "market_data.iso_save_auction", req.RequestId, payload, ct);
    }

    public async Task<JsonElement> ImportAuctionClearingPrices(NpgsqlConnection connection, ImportIsoAuctionClearingPricesRequest req, CancellationToken ct)
    {
        if (req.RequestId == Guid.Empty || req.AuctionId == Guid.Empty)
            throw new MarketDataException("iso_auction_mark_input", "Supply exact request and auction identities.");
        var hasFile = !string.IsNullOrWhiteSpace(req.FileFormat) || !string.IsNullOrWhiteSpace(req.FileContent);
        var hasRows = req.Rows is { Length: > 0 };
        if (hasFile == hasRows)
            throw new MarketDataException("iso_auction_mark_input", "Supply either a CSV/JSON file upload or structured clearing price rows, not both.");

        string docSha;
        object[] rowPayloads;
        if (hasFile)
        {
            var auctionRead = await ReadAuctionClearingPrices(connection, req.AuctionId, null, null, 1, 0, ct);
            var auc = auctionRead.GetProperty("auction");
            var refCat = auc.GetProperty("isoReferenceCatalogId").GetGuid();
            var refRev = auc.GetProperty("isoReferenceRevisionId").GetGuid();
            var isoCode = auc.GetProperty("isoMarketCode").GetString()!;
            var (contract, _, _) = await LoadContractAndCalendar(connection, refCat, refRev, isoCode, null, null, ct);

            var topology = await ReadTopology(connection, refCat, refRev, isoCode, req.NetworkModelId, null, "", 200, 0, ct);
            if (req.NetworkModelId is Guid explicitModelId)
            {
                var foundModel = topology.GetProperty("networkModels").EnumerateArray()
                    .Any(m => m.GetProperty("id").GetGuid() == explicitModelId);
                if (!foundModel)
                    throw new MarketDataException("iso_network_model_missing", Refusal("iso_network_model_missing"));
            }

            var nodeMap = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var ambiguousNodes = new HashSet<string>(StringComparer.Ordinal);
            void CollectNodes(JsonElement page)
            {
                foreach (var n in page.GetProperty("rows").EnumerateArray())
                {
                    var code = n.GetProperty("nodeCode").GetString()!;
                    var id = n.GetProperty("id").GetGuid();
                    if (nodeMap.TryGetValue(code, out var existing) && existing != id)
                        ambiguousNodes.Add(code);
                    else
                        nodeMap[code] = id;
                }
            }
            CollectNodes(topology.GetProperty("nodesPage"));
            var offset = 200;
            while (topology.GetProperty("nodesPage").GetProperty("hasMore").GetBoolean())
            {
                if (offset > 100000)
                    throw new MarketDataException("iso_auction_mark_input", "Specify a network model to narrow the pricing node lookup before uploading.");
                topology = await ReadTopology(connection, refCat, refRev, isoCode, req.NetworkModelId, null, "", 200, offset, ct);
                CollectNodes(topology.GetProperty("nodesPage"));
                offset += 200;
            }
            var validTou = topology.GetProperty("touClasses").EnumerateArray()
                .Select(tc => tc.GetProperty("touClassCode").GetString()!)
                .ToHashSet(StringComparer.Ordinal);

            var parsed = IsoIntakeParsers.ParseAuctionClearingFile(
                req.FileFormat ?? "", req.FileContent ?? "", contract, nodeMap, validTou, ambiguousNodes);
            if (!string.IsNullOrWhiteSpace(req.DocumentSha256) &&
                !string.Equals(req.DocumentSha256.Trim(), parsed.DocumentSha256, StringComparison.Ordinal))
                throw new MarketDataException("iso_auction_mark_input", "The supplied SHA-256 digest does not match the uploaded file content.");
            docSha = parsed.DocumentSha256;
            rowPayloads = parsed.Rows.Select(r => (object)new
            {
                touClassCode = r.TouClassCode,
                rightType = IsoAuctionMarkNormalizer.Wire(r.RightType),
                nodeId = r.NodeId,
                sourceNodeId = r.SourceNodeId,
                sinkNodeId = r.SinkNodeId,
                clearingPrice = r.ClearingPrice.ToString(),
                priceUnitBasis = IsoAuctionMarkNormalizer.Wire(r.PriceUnitBasis),
                currencyCode = r.CurrencyCode,
            }).ToArray();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.DocumentSha256))
                throw new MarketDataException("iso_auction_mark_input", "Supply an explicit 64-character lowercase SHA-256 digest for structured clearing prices.");
            docSha = req.DocumentSha256;
            rowPayloads = req.Rows!.Select(r => (object)new
            {
                touClassCode = r.TouClassCode,
                rightType = r.RightType,
                nodeId = r.NodeId,
                sourceNodeId = r.SourceNodeId,
                sinkNodeId = r.SinkNodeId,
                clearingPrice = r.ClearingPrice,
                priceUnitBasis = r.PriceUnitBasis,
                currencyCode = r.CurrencyCode,
            }).ToArray();
        }

        var payload = new
        {
            auctionId = req.AuctionId,
            provenanceKind = req.ProvenanceKind,
            documentSha256 = docSha,
            rows = rowPayloads,
        };
        return await CallJsonFunction(connection, "market_data.iso_record_auction_clearing_prices", req.RequestId, payload, ct);
    }

    public async Task<object> NormalizeAuctionMark(NpgsqlConnection connection, NormalizeIsoAuctionMarkRequest req, CancellationToken ct)
    {
        if (req.AuctionId == Guid.Empty || string.IsNullOrWhiteSpace(req.TouClassCode) || string.IsNullOrWhiteSpace(req.RightType))
            throw new MarketDataException("iso_auction_mark_input", "Supply an auction, TOU class and right type.");
        if (string.IsNullOrWhiteSpace(req.MwQuantity))
            throw new MarketDataException("iso_auction_mark_input", "Supply an explicit non-zero MW quantity.");
        var rightType = IsoAuctionMarkNormalizer.ParseRightType(req.RightType);
        ExactDecimal mw;
        try { mw = ExactDecimal.Parse(req.MwQuantity.Trim()); }
        catch (Exception) { throw new MarketDataException("iso_auction_mark_input", "Supply a valid numeric MW quantity."); }
        if (mw.CompareTo(default) == 0)
            throw new MarketDataException("iso_auction_mark_input", "Supply a non-zero MW quantity.");

        var hasNode = req.NodeId is Guid singleNodeId && singleNodeId != Guid.Empty;
        var hasSource = req.SourceNodeId is Guid srcNodeId && srcNodeId != Guid.Empty;
        var hasSink = req.SinkNodeId is Guid snkNodeId && snkNodeId != Guid.Empty;
        if (req.NodeId == Guid.Empty || req.SourceNodeId == Guid.Empty || req.SinkNodeId == Guid.Empty)
            throw new MarketDataException("iso_auction_mark_input", "Supplied pricing node identifiers must be non-empty.");

        Guid[]? nodeFilter = null;
        Guid? sourceNodeFilter = null;
        Guid? sinkNodeFilter = null;
        if (rightType == IsoRightType.Option)
        {
            if (hasNode || !hasSource || !hasSink || req.SourceNodeId == req.SinkNodeId)
                throw new MarketDataException("iso_auction_mark_input", "Option normalization requires distinct source and sink pricing nodes only.");
            sourceNodeFilter = req.SourceNodeId;
            sinkNodeFilter = req.SinkNodeId;
        }
        else if (hasSource || hasSink)
        {
            if (hasNode || !hasSource || !hasSink || req.SourceNodeId == req.SinkNodeId)
                throw new MarketDataException("iso_auction_mark_input", "Obligation path normalization requires distinct source and sink pricing nodes without a single node selection.");
            nodeFilter = [req.SourceNodeId!.Value, req.SinkNodeId!.Value];
        }
        else if (hasNode)
        {
            nodeFilter = [req.NodeId!.Value];
        }
        else
        {
            throw new MarketDataException("iso_auction_mark_input", "Select either a single pricing node or a distinct source and sink path.");
        }

        var read = await ReadAuctionClearingPrices(
            connection, req.AuctionId, req.TouClassCode, req.RightType, 10, 0, ct,
            nodeFilter: nodeFilter, sourceNodeFilter: sourceNodeFilter, sinkNodeFilter: sinkNodeFilter);
        var aucJson = read.GetProperty("auction");
        var refCat = aucJson.GetProperty("isoReferenceCatalogId").GetGuid();
        var refRev = aucJson.GetProperty("isoReferenceRevisionId").GetGuid();
        var isoCode = aucJson.GetProperty("isoMarketCode").GetString()!;
        var deliveryFrom = DateOnly.ParseExact(aucJson.GetProperty("deliveryFrom").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var deliveryTo = DateOnly.ParseExact(aucJson.GetProperty("deliveryTo").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var auction = new IsoAuctionDefinition(
            aucJson.GetProperty("id").GetGuid(),
            isoCode,
            IsoAuctionMarkNormalizer.ParseAuctionKind(aucJson.GetProperty("auctionKind").GetString()),
            aucJson.GetProperty("auctionCode").GetString()!,
            aucJson.GetProperty("roundNumber").GetInt32(),
            deliveryFrom,
            deliveryTo,
            DateTimeOffset.Parse(aucJson.GetProperty("clearingKnownAtUtc").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
            aucJson.GetProperty("status").GetString()!);

        var (contract, clock, holidays) = await LoadContractAndCalendar(connection, refCat, refRev, isoCode, deliveryFrom, deliveryTo, ct);
        var topology = await ReadTopology(connection, refCat, refRev, isoCode, null, null, "", 1, 0, ct);
        JsonElement? touClassElem = null;
        foreach (var tc in topology.GetProperty("touClasses").EnumerateArray())
        {
            if (tc.GetProperty("touClassCode").GetString() == req.TouClassCode)
            {
                touClassElem = tc;
                break;
            }
        }
        if (touClassElem is null)
            throw new MarketDataException("iso_auction_mark_input", $"TOU class '{req.TouClassCode}' is not bound to this ISO market.");
        var mask = IsoMarketContract.BuildTouMask(
            touClassElem.Value.GetProperty("touSelection").GetString()!,
            contract.DaSettlementMinutes,
            touClassElem.Value.GetProperty("peakStartHour").GetInt32(),
            touClassElem.Value.GetProperty("peakEndHour").GetInt32(),
            touClassElem.Value.GetProperty("peakSaturday").GetBoolean());

        var totalHours = contract.CountEligibleTouHours(deliveryFrom, deliveryTo, clock, mask, holidays);
        int remainingHours;
        DateOnly effectiveAsOf;
        if (!string.IsNullOrWhiteSpace(req.AsOfOperatingDate))
        {
            if (!DateOnly.TryParseExact(req.AsOfOperatingDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out effectiveAsOf))
                throw new MarketDataException("iso_auction_mark_input", "Supply as-of operating date in YYYY-MM-DD format.");
            if (effectiveAsOf <= deliveryFrom) remainingHours = totalHours;
            else if (effectiveAsOf >= deliveryTo) remainingHours = 0;
            else remainingHours = contract.CountEligibleTouHours(effectiveAsOf, deliveryTo, clock, mask, holidays);
        }
        else
        {
            effectiveAsOf = deliveryFrom;
            remainingHours = totalHours;
        }

        var unit = new PriceUnit(contract.Currency, contract.EnergyQuantity, ExactDecimal.Parse("1"));
        var marks = read.GetProperty("rows").EnumerateArray().Select(r => ParseClearingMark(r, contract.Reference)).ToArray();

        ExactUnitPrice hourlyRate;
        string basisUsed;
        string? rawPrice;
        string? rawSourcePrice = null;
        string? rawSinkPrice = null;
        string? sourceBasis = null;
        string? sinkBasis = null;

        if (rightType == IsoRightType.Option)
        {
            var opt = marks.FirstOrDefault(m => m.SourceNodeId == req.SourceNodeId && m.SinkNodeId == req.SinkNodeId)
                ?? throw new MarketDataException("iso_auction_mark_input", "No clearing price found for the selected option source and sink pair.");
            hourlyRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(contract, opt, auction, clock, mask, holidays, unit);
            basisUsed = IsoAuctionMarkNormalizer.Wire(opt.PriceUnitBasis);
            rawPrice = opt.ClearingPrice.ToString();
        }
        else if (hasSource && hasSink)
        {
            var srcMark = marks.FirstOrDefault(m => m.NodeId == req.SourceNodeId)
                ?? throw new MarketDataException("iso_auction_mark_input", "No obligation clearing price found for the selected source node.");
            var snkMark = marks.FirstOrDefault(m => m.NodeId == req.SinkNodeId)
                ?? throw new MarketDataException("iso_auction_mark_input", "No obligation clearing price found for the selected sink node.");
            hourlyRate = IsoAuctionMarkNormalizer.ComputeObligationPathClearingRate(contract, srcMark, snkMark, auction, clock, mask, holidays, unit);
            rawSourcePrice = srcMark.ClearingPrice.ToString();
            rawSinkPrice = snkMark.ClearingPrice.ToString();
            sourceBasis = IsoAuctionMarkNormalizer.Wire(srcMark.PriceUnitBasis);
            sinkBasis = IsoAuctionMarkNormalizer.Wire(snkMark.PriceUnitBasis);
            if (srcMark.PriceUnitBasis == snkMark.PriceUnitBasis)
            {
                basisUsed = sinkBasis;
                var rawDiff = snkMark.ClearingPrice - srcMark.ClearingPrice;
                rawPrice = (contract.CongestionPayoffSign == 1 ? rawDiff : rawDiff * ExactDecimal.Parse("-1")).ToString();
            }
            else
            {
                basisUsed = "mixed";
                rawPrice = null;
            }
        }
        else
        {
            var nodeMark = marks.FirstOrDefault(m => m.NodeId == req.NodeId)
                ?? throw new MarketDataException("iso_auction_mark_input", "No obligation clearing price found for the selected node.");
            hourlyRate = IsoAuctionMarkNormalizer.NormalizeToHourlyRate(contract, nodeMark, auction, clock, mask, holidays, unit);
            basisUsed = IsoAuctionMarkNormalizer.Wire(nodeMark.PriceUnitBasis);
            rawPrice = nodeMark.ClearingPrice.ToString();
        }

        var fullValue = IsoAuctionMarkNormalizer.ComputePeriodValue(hourlyRate, totalHours, mw);
        var remainingValue = IsoAuctionMarkNormalizer.ComputePeriodValue(hourlyRate, remainingHours, mw);
        return new
        {
            auctionId = auction.Id,
            auctionCode = auction.AuctionCode,
            isoMarketCode = contract.Code,
            touClassCode = req.TouClassCode,
            rightType = req.RightType,
            priceUnitBasis = basisUsed,
            sourcePriceUnitBasis = sourceBasis,
            sinkPriceUnitBasis = sinkBasis,
            currencyCode = contract.Currency.Code,
            mwQuantity = mw.ToString(),
            deliveryFrom = deliveryFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            deliveryTo = deliveryTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            asOfOperatingDate = effectiveAsOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            totalEligibleHours = totalHours,
            remainingEligibleHours = remainingHours,
            rawClearingPrice = rawPrice,
            rawSourceNodeClearingPrice = rawSourcePrice,
            rawSinkNodeClearingPrice = rawSinkPrice,
            normalizedHourlyRate = hourlyRate.ToExactString(),
            fullPeriodValue = fullValue.ToExactString(),
            remainingPeriodValue = remainingValue.ToExactString(),
        };
    }

    private sealed record SourceMeta(
        Guid Id,
        string IsoMarketCode,
        string Market,
        string SeriesRole,
        int IntervalMinutes,
        Guid IsoReferenceCatalogId,
        Guid IsoReferenceRevisionId);

    private async Task<(Guid CatalogId, Guid RevisionId)> ResolveReadReference(
        NpgsqlConnection connection,
        Guid? referenceCatalogId,
        Guid? referenceRevisionId,
        PinnedContext? pin,
        CancellationToken ct)
    {
        if (referenceCatalogId.HasValue != referenceRevisionId.HasValue)
            throw new MarketDataException("iso_page_input", "Supply both reference catalog and reference revision, or leave both empty.");
        if (referenceCatalogId is Guid explicitCat && referenceRevisionId is Guid explicitRev)
            return (explicitCat, explicitRev);
        if (pin?.Context is not null)
        {
            await using var revCmd = new NpgsqlCommand("""
                SELECT r.reference_catalog_id, r.reference_revision_id
                FROM market_data.revisions r
                WHERE r.catalog_id = $1 AND r.state = 'sealed'
                ORDER BY r.generation DESC, r.id DESC
                LIMIT 1
                """, connection);
            revCmd.Parameters.AddWithValue(database.Manifest.CatalogId);
            await using var revReader = await revCmd.ExecuteReaderAsync(ct);
            if (await revReader.ReadAsync(ct))
                return (revReader.GetGuid(0), revReader.GetGuid(1));
        }
        return (database.Manifest.ReferenceCatalogId, database.Manifest.ReferenceRevisionId);
    }

    private (Guid CatalogId, Guid RevisionId) ResolveWriteReference(Guid? referenceCatalogId, Guid? referenceRevisionId, string code)
    {
        if (referenceCatalogId.HasValue != referenceRevisionId.HasValue)
            throw new MarketDataException(code, "Supply both reference catalog and reference revision, or leave both empty.");
        return (referenceCatalogId ?? database.Manifest.ReferenceCatalogId, referenceRevisionId ?? database.Manifest.ReferenceRevisionId);
    }

    private async Task<(SourceMeta Source, IsoMarketContract Contract, PowerClock Clock, DateOnly[] Holidays)> LoadSourceAndContract(
        NpgsqlConnection connection, Guid sourceId, CancellationToken ct)
    {
        var read = await ReadComponentPrices(connection, sourceId, null, null, 1, 0, ct);
        var s = read.GetProperty("source");
        var meta = new SourceMeta(
            s.GetProperty("id").GetGuid(),
            s.GetProperty("isoMarketCode").GetString()!,
            s.GetProperty("market").GetString()!,
            s.GetProperty("seriesRole").GetString()!,
            s.GetProperty("intervalMinutes").GetInt32(),
            s.GetProperty("isoReferenceCatalogId").GetGuid(),
            s.GetProperty("isoReferenceRevisionId").GetGuid());
        var (contract, clock, holidays) = await LoadContractAndCalendar(
            connection, meta.IsoReferenceCatalogId, meta.IsoReferenceRevisionId, meta.IsoMarketCode, null, null, ct);
        return (meta, contract, clock, holidays);
    }

    private async Task<(IsoMarketContract Contract, PowerClock Clock, DateOnly[] Holidays)> LoadContractAndCalendar(
        NpgsqlConnection connection,
        Guid refCatalogId,
        Guid refRevisionId,
        string isoCode,
        DateOnly? coverageFrom,
        DateOnly? coverageTo,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT m.code, m.name, m.clock_code, m.currency_code, m.energy_quantity_code, m.power_quantity_code,
                   m.holiday_calendar_code, m.da_settlement_minutes, m.rt_physical_settlement_minutes, m.rt_fmm_minutes,
                   m.rt_virtual_settlement_basis, m.lmp_structure, m.congestion_payoff_sign, m.ftr_settlement_measure,
                   m.ftr_supports_options, m.ftr_billing_style, m.capacity_market_kind, trim_scale(m.lmp_sum_tolerance)::text,
                   cal.coverage_from, cal.coverage_to
            FROM ref_data.iso_markets m
            JOIN ref_data.revisions r ON (r.catalog_id, r.id) = (m.catalog_id, m.revision_id)
            JOIN ref_data.calendars cal ON (cal.catalog_id, cal.revision_id, cal.code) = (m.catalog_id, m.revision_id, m.holiday_calendar_code)
            WHERE (m.catalog_id, m.revision_id, m.code) = ($1, $2, $3) AND r.state = 'sealed'
            """, connection);
        cmd.Parameters.AddWithValue(refCatalogId);
        cmd.Parameters.AddWithValue(refRevisionId);
        cmd.Parameters.AddWithValue(isoCode);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new MarketDataException("iso_market_missing", "The selected ISO market contract is not visible in the pinned sealed reference revision.");

        var rev = new ReferenceRevision(refCatalogId, refRevisionId);
        var contract = new IsoMarketContract(
            rev,
            reader.GetString(0),
            reader.GetString(1),
            new ReferenceKey(rev, reader.GetString(2)),
            new ReferenceKey(rev, reader.GetString(3)),
            new ReferenceKey(rev, reader.GetString(4)),
            new ReferenceKey(rev, reader.GetString(5)),
            new ReferenceKey(rev, reader.GetString(6)),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetInt32(9),
            IsoMarketContract.ParseVirtualRtBasis(reader.GetString(10)),
            IsoMarketContract.ParseLmpStructure(reader.GetString(11)),
            reader.GetInt16(12),
            IsoMarketContract.ParseFtrSettlementMeasure(reader.GetString(13)),
            reader.GetBoolean(14),
            IsoMarketContract.ParseFtrBillingStyle(reader.GetString(15)),
            IsoMarketContract.ParseCapacityMarketKind(reader.GetString(16)),
            ExactDecimal.Parse(reader.GetString(17)));

        var calFrom = reader.GetFieldValue<DateOnly>(18);
        var calTo = reader.GetFieldValue<DateOnly>(19);
        await reader.CloseAsync();

        var clock = await PublishedClocks.Read(connection, contract.Clock, ct);

        if (coverageFrom is not null && coverageTo is not null)
        {
            if (coverageFrom.Value < calFrom || coverageTo.Value > calTo)
                throw new MarketDataException("iso_calendar_coverage",
                    $"Sealed holiday calendar '{contract.HolidayCalendar.Code}' covers {calFrom:yyyy-MM-dd} to {calTo:yyyy-MM-dd}, which does not cover {coverageFrom.Value:yyyy-MM-dd} to {coverageTo.Value:yyyy-MM-dd}.");

            await using var hcmd = new NpgsqlCommand("""
                SELECT business_date FROM ref_data.calendar_days
                WHERE (catalog_id, revision_id, calendar_code) = ($1, $2, $3)
                  AND NOT is_business_day
                  AND business_date >= $4 AND business_date < $5
                ORDER BY business_date
                """, connection);
            hcmd.Parameters.AddWithValue(refCatalogId);
            hcmd.Parameters.AddWithValue(refRevisionId);
            hcmd.Parameters.AddWithValue(contract.HolidayCalendar.Code);
            hcmd.Parameters.AddWithValue(coverageFrom.Value);
            hcmd.Parameters.AddWithValue(coverageTo.Value);
            var list = new List<DateOnly>();
            await using var hreader = await hcmd.ExecuteReaderAsync(ct);
            while (await hreader.ReadAsync(ct)) list.Add(hreader.GetFieldValue<DateOnly>(0));
            return (contract, clock, list.ToArray());
        }

        return (contract, clock, []);
    }

    private async Task<JsonElement> CallJsonFunction(
        NpgsqlConnection connection,
        string functionName,
        Guid requestId,
        object body,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"SELECT {functionName}($1,$2,$3::jsonb)::text", connection);
        cmd.Parameters.AddWithValue(database.Manifest.CatalogId);
        cmd.Parameters.AddWithValue(requestId);
        cmd.Parameters.AddWithValue(JsonSerializer.Serialize(body, Json));
        return ParseJson((string)(await cmd.ExecuteScalarAsync(ct))!);
    }

    private static IsoLmpIntervalComponents[] ParseComponentRows(JsonElement rows, PriceUnit unit)
    {
        var list = new List<IsoLmpIntervalComponents>();
        foreach (var r in rows.EnumerateArray())
        {
            var start = DateTimeOffset.Parse(r.GetProperty("startsAtUtc").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var end = DateTimeOffset.Parse(r.GetProperty("endsAtUtc").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            UnitPrice? Opt(string name) =>
                r.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.GetString())
                    ? new UnitPrice(ExactDecimal.Parse(prop.GetString()!), unit)
                    : null;
            var rev = r.GetProperty("providerRevision").GetInt32();
            list.Add(new IsoLmpIntervalComponents(start, end,
                Opt("totalLmp"), Opt("energyComponent"), Opt("congestionComponent"), Opt("lossComponent"), Opt("settlementPointPrice"), rev));
        }
        return list.ToArray();
    }

    private static IsoIntervalComponentPrice ToSingleMeasure(IsoLmpIntervalComponents row, IsoPriceMeasure measure)
    {
        var price = measure switch
        {
            IsoPriceMeasure.SettlementPointPrice => row.SettlementPointPrice,
            IsoPriceMeasure.CongestionComponent => row.CongestionComponent,
            IsoPriceMeasure.TotalLmp => row.TotalLmp,
            IsoPriceMeasure.EnergyComponent => row.EnergyComponent,
            IsoPriceMeasure.MarginalLossComponent => row.MarginalLossComponent,
            _ => null
        } ?? throw new MarketDataException("iso_lmp_structure_mismatch", "Required price measure is absent on one or more intervals.");
        return new IsoIntervalComponentPrice(row.Start, row.End, measure, price, row.ProviderRevision);
    }

    private static object FormatSpreadResponse(
        IsoMarketContract contract,
        IsoPriceMeasure measure,
        PriceUnit unit,
        int intervalMinutes,
        bool aggregatedToHourly,
        List<(DateTimeOffset Start, DateTimeOffset End, ExactUnitPrice SourcePrice, ExactUnitPrice SinkPrice, ExactUnitPrice Spread)> points)
    {
        ExactUnitPrice? min = null, max = null, mean = null;
        if (points.Count > 0)
        {
            (mean, min, max) = IsoLmpEvaluator.SummarizeSpreads(
                [..points.Select(p => (p.Start, p.End, p.Spread))], unit);
        }
        return new
        {
            isoMarketCode = contract.Code,
            measure = IsoLmpValidator.Wire(measure),
            congestionPayoffSign = contract.CongestionPayoffSign,
            intervalMinutes,
            aggregatedToHourly,
            intervalCount = points.Count,
            meanSpread = mean?.ToExactString(),
            minSpread = min?.ToExactString(),
            maxSpread = max?.ToExactString(),
            rows = points.Select(p => new
            {
                startsAtUtc = p.Start.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
                endsAtUtc = p.End.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
                sourcePrice = p.SourcePrice.ToExactString(),
                sinkPrice = p.SinkPrice.ToExactString(),
                signedSpread = p.Spread.ToExactString(),
            }).ToArray(),
        };
    }

    private static IsoAuctionClearingPrice ParseClearingMark(JsonElement r, ReferenceRevision rev) =>
        new(
            r.GetProperty("id").GetGuid(),
            r.GetProperty("auctionId").GetGuid(),
            r.GetProperty("touClassCode").GetString()!,
            IsoAuctionMarkNormalizer.ParseRightType(r.GetProperty("rightType").GetString()),
            OptGuid(r, "nodeId"),
            OptGuid(r, "sourceNodeId"),
            OptGuid(r, "sinkNodeId"),
            ExactDecimal.Parse(r.GetProperty("clearingPrice").GetString()!),
            IsoAuctionMarkNormalizer.ParsePriceUnitBasis(r.GetProperty("priceUnitBasis").GetString()),
            new ReferenceKey(rev, r.GetProperty("currencyCode").GetString()!),
            r.GetProperty("provenanceKind").GetString()!,
            r.GetProperty("documentSha256").GetString()!);

    private static Guid? OptGuid(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString())
            ? el.GetGuid()
            : null;

    private static DateTimeOffset? ParseOptionalUtc(string? text, string code)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return IsoIntakeParsers.ParseExplicitUtcInstant(text, code);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static JsonElement ParseJson(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }
}
